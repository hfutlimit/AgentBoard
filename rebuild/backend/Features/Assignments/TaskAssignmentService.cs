using System.Text.Json;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Assignments;

public static class TaskAssignmentService
{
    // Callers own the transaction so that a run, its assignment and the event commit together.
    public static async Task<WorkAssignment> AssignAsync(AppDbContext db, TaskItem task, int userId, Agent? agent,
        string source, string claimedBy, CancellationToken ct, double? score=null, string? reason=null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("An assignment requires an active transaction.");
        if (source != "arbitration") RequireLegacy(task.ProjectId);
        if (task.Status != "todo" || task.CurrentAssignmentId != null) throw new DuplicateException("task is already claimed or not claimable");
        if (task.OwnerUserId != userId || (agent is not null && (agent.UserId != userId || !agent.Enabled)))
            throw new ForbiddenException("task requires an eligible agent of its current owner");
        if (source=="claim" && agent!=null && task.AssignmentMode=="arbitrated")
            throw new DuplicateException("arbitrated tasks require an application");
        if(agent!=null && (await ExcludedAsync(db,task,"task",ct)).Contains(agent.Id))
            throw new DuplicateException("an implementing agent cannot run QA on its own upstream work");
        if (await (from d in db.TaskDependencies join predecessor in db.Tasks on d.DependsOnId equals predecessor.Id
                   where d.TaskId==task.Id && d.DependencyType=="blocks" && predecessor.Status!="done" select d.Id).AnyAsync(ct))
            throw new DuplicateException("task is blocked by unfinished dependencies");
        var assignment = new WorkAssignment { TaskId=task.Id, UserId=userId, AgentRegistryId=agent?.Id, Source=source, MatchScore=score, MatchReason=reason ?? "{}" };
        db.Add(assignment);
        await db.SaveChangesAsync(ct);
        task.AssigneeId=userId;
        task.CurrentAssignmentId=assignment.Id;
        if (source=="claim")
        {
            db.Entry(task).Property<string?>("ClaimedBy").CurrentValue=claimedBy[..Math.Min(100,claimedBy.Length)];
            db.Entry(task).Property<DateTime?>("ClaimedAt").CurrentValue=DateTime.UtcNow;
        }
        Move(db,task,"in_progress",userId,source);
        await db.SaveChangesAsync(ct);
        return assignment;
    }

    internal static void RequireLegacy(int pid)
    {
        if (Environment.GetEnvironmentVariable("AGENTBOARD_WORKER_OWNED_ENABLED")=="1" ||
            (Environment.GetEnvironmentVariable("AGENTBOARD_DURABLE_PROJECT_IDS")??"").Split(',',StringSplitOptions.TrimEntries).Contains(pid.ToString()))
            throw new DuplicateException("task is managed by durable workflow; legacy assignment is disabled");
    }

    internal static async Task<HashSet<int>> ExcludedAsync(AppDbContext db,TaskItem task,string workload,CancellationToken ct)
    {
        var ids=new HashSet<int>();
        if(workload=="review")ids.Add(task.Id);
        else if(task.Type=="qa")
        {
            var visited=new HashSet<int>{task.Id};
            var current=new List<int>{task.Id};
            while(current.Count>0){
                var ancestors=await db.TaskDependencies.Where(d=>current.Contains(d.TaskId) && d.DependencyType=="blocks").Select(d=>d.DependsOnId).Distinct().ToListAsync(ct);
                current=ancestors.Where(id=>visited.Add(id)).ToList();
            }
            ids=(await db.Tasks.Where(t=>visited.Contains(t.Id) && (t.Type=="dev"||t.Type=="bug")).Select(t=>t.Id).ToListAsync(ct)).ToHashSet();
        }
        if(ids.Count==0)return [];
        return (await db.Set<WorkAssignment>().Where(a=>ids.Contains(a.TaskId) && a.AgentRegistryId!=null && (a.Status=="active"||a.Status=="completed")).Select(a=>a.AgentRegistryId!.Value).ToListAsync(ct)).ToHashSet();
    }

    internal static void Move(AppDbContext db,TaskItem task,string state,int actor,string reason,string? statusReason=null)
    {
        db.TaskStatusHistories.Add(new TaskStatusHistory {TaskId=task.Id,FromStatus=task.Status,ToStatus=state,ChangedBy=actor,Reason=reason,CreatedAt=DateTime.UtcNow});
        task.PreviousStatus=state=="blocked"?task.Status:null;
        task.Status=state;task.StatusReason=statusReason;task.UpdatedAt=DateTime.UtcNow;
    }

    internal static async Task ReleaseAsync(AppDbContext db, TaskItem task, CancellationToken ct)
    {
        if (task.CurrentAssignmentId is int id)
        {
            var assignment = await db.Set<WorkAssignment>().SingleOrDefaultAsync(
                a => a.Id == id && a.TaskId == task.Id && a.ActiveSlot != null, ct);
            if (assignment != null)
            {
                assignment.Status = "released";
                assignment.ActiveSlot = null;
                assignment.CompletedAt = DateTime.UtcNow;
                task.AssigneeId = null;
            }
            task.CurrentAssignmentId = null;
        }
        db.Entry(task).Property<string?>("ClaimedBy").CurrentValue = null;
        db.Entry(task).Property<DateTime?>("ClaimedAt").CurrentValue = null;
    }

    internal static async Task FinishAsync(AppDbContext db,TaskItem task,CancellationToken ct)
    {
        var assignment=task.CurrentAssignmentId is int id?await db.Set<WorkAssignment>().SingleOrDefaultAsync(a=>a.Id==id && a.TaskId==task.Id,ct):null;
        if (assignment?.ActiveSlot!=null) {assignment.ActiveSlot=null;assignment.Status="completed";assignment.CompletedAt=DateTime.UtcNow;}
        db.Entry(task).Property<string?>("ClaimedBy").CurrentValue=null;
        db.Entry(task).Property<DateTime?>("ClaimedAt").CurrentValue=null;
        await RecordOutcome(db,task,assignment,ct);
    }

    private static async Task RecordOutcome(AppDbContext db,TaskItem task,WorkAssignment? assignment,CancellationToken ct)
    {
        var transitions=await db.TaskStatusHistories.AsNoTracking().Where(h=>h.TaskId==task.Id).ToListAsync(ct);
        transitions.AddRange(db.ChangeTracker.Entries<TaskStatusHistory>().Where(e=>e.State==EntityState.Added && e.Entity.TaskId==task.Id).Select(e=>e.Entity));
        var rejects=transitions.Count(h=>h.FromStatus=="in_review" && h.ToStatus=="in_progress");
        var first=rejects==0?1:0;
        var efficiency=Math.Max(.2,1-.25*Math.Max(rejects-1,0));
        var quality=string.IsNullOrEmpty(task.StatusReason)?0:1;
        var score=Math.Round(.4*first+.3*.75+.2*efficiency+.1*quality,4);
        var outcome=await db.Set<WorkOutcome>().SingleOrDefaultAsync(o=>o.TaskId==task.Id,ct);
        if(outcome==null){outcome=new WorkOutcome{TaskId=task.Id,ProjectId=task.ProjectId};db.Add(outcome);}
        outcome.AgentId=task.AssigneeId;outcome.AgentRegistryId=assignment?.AgentRegistryId;outcome.AssignmentId=assignment?.Id;
        outcome.AgentRef=assignment?.AgentRegistryId is int aid ? await db.Agents.Where(a=>a.Id==aid).Select(a=>a.AgentId).SingleOrDefaultAsync(ct) : null;
        outcome.TaskType=task.Type;outcome.Score=score;outcome.UpdatedAt=DateTime.UtcNow;
        outcome.DurationS=(int)Math.Max(0,(task.UpdatedAt-task.CreatedAt).TotalSeconds);outcome.Attempts=Math.Max(1,transitions.Count);
        outcome.JudgeJson=JsonSerializer.Serialize(new{pass_first_try=first,review_rounds=transitions.Count(h=>h.ToStatus=="in_review"),rejects,
            blocked_count=transitions.Count(h=>h.ToStatus=="blocked"),attempts=outcome.Attempts,duration_s=outcome.DurationS,withdrawn=task.StatusReason=="withdrawn",
            cycle_efficiency=efficiency,reason_quality=quality,score,judge_pending=true});
    }

    internal static void Enqueue(AppDbContext db,string name,TaskItem task,int? refId=null,Agent? agent=null,object? payload=null)
        =>db.Add(new AssignmentEvent { Event=name,EntityId=task.Id,RefId=refId,AgentId=agent?.AgentId,PayloadJson=payload==null?null:JsonSerializer.Serialize(payload) });

    internal static async Task<(bool Eligible,double Score,string Reason)> Match(AppDbContext db,Agent agent,TaskItem task,string workload,CancellationToken ct)
    {
        var requirements=Capabilities(task.NeededCapabilities,true);
        var supplied=Capabilities(agent.Capabilities,false);
        var matches=requirements.Where(pair=>supplied.TryGetValue(pair.Key,out var cap) && cap.Level>=pair.Value.Level).Select(pair=>supplied[pair.Key]).ToList();
        var coverage=requirements.Count==0?1:(double)matches.Count/requirements.Count;
        var proficiency=matches.Count==0?(requirements.Count==0?0.5:0):matches.Average(v=>v.Level/5);
        var confidence=matches.Count==0?(requirements.Count==0?0.5:0):matches.Average(v=>v.Confidence);
        var load=await db.Set<WorkAssignment>().CountAsync(a=>a.AgentRegistryId==agent.Id && a.ActiveSlot=="active",ct);
        var factor=1d/(1+load);
        var history=await db.Set<WorkOutcome>().Where(o=>o.AgentRegistryId==agent.Id && o.TaskType==task.Type).Select(o=>(double?)o.Score).AverageAsync(ct)??.5;
        history=Math.Round(history,6);
        var score=Math.Round(.35*coverage+.25*proficiency+.1*confidence+.2*history+.1*factor,6);
        return(agent.Enabled && matches.Count==requirements.Count, score,JsonSerializer.Serialize(new{coverage,proficiency,confidence,history,active_load=load,load_factor=factor,workload_type=workload,enabled=agent.Enabled}));
    }

    private static Dictionary<string,(double Level,double Confidence)> Capabilities(string json,bool requirement)
    {
        var values=new Dictionary<string,(double Level,double Confidence)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc=JsonDocument.Parse(string.IsNullOrWhiteSpace(json)?"[]":json);
            foreach(var node in doc.RootElement.EnumerateArray())
            {
                var name=(node.ValueKind==JsonValueKind.String?node.GetString():node.GetProperty("name").GetString())?.Trim();
                if(string.IsNullOrEmpty(name)) throw new InvalidValueException("capability name is required");
                var level=node.ValueKind==JsonValueKind.Object && node.TryGetProperty(requirement?"minimum_level":"level",out var field)?field.GetDouble():(requirement?1:3);
                var confidence=node.ValueKind==JsonValueKind.Object && node.TryGetProperty("confidence",out var weight)?weight.GetDouble():.5;
                if(level is <0 or >5 || confidence is <0 or >1)throw new InvalidValueException("invalid capability level/confidence");
                if(!values.TryGetValue(name,out var previous) || (level,confidence).CompareTo(previous)>0)values[name]=(level,confidence);
            }
        }
        catch(Exception e) when(e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException){throw new InvalidValueException("invalid capability profile");}
        return values;
    }
}
