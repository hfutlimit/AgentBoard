using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Assignments;

public sealed partial class AssignmentController
{
    [HttpPost("tasks/{id:int}/submit-review")]
    public async Task<IActionResult> Submit(int id,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);
        if(task.Status!="in_progress" || (task.AssigneeId!=UserId && !actor.IsAdmin))
            throw new InvalidValueException("only the assignee or admin can submit an in_progress task");
        TaskAssignmentService.Move(db,task,"in_review",UserId,"submit review");
        TaskAssignmentService.Enqueue(db,"task.ready_for_review",task,task.AssigneeId);
        if(!db.Entry(task).Property<bool>("NeedsHumanConfirmation").CurrentValue)
            TaskAssignmentService.Enqueue(db,"task.review_assignment_needed",task,task.AssigneeId,payload:new{route="internal"});
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(Wire(task));
    }

    private async Task<List<(Agent Agent, AgentInstance Instance, double Score)>> Runnable(TaskItem task,string workload,CancellationToken ct)
    {
        var excluded=await TaskAssignmentService.ExcludedAsync(db,task,workload,ct);
        var candidates=await (from a in db.Agents join instance in db.AgentInstances on a.AgentId equals instance.AgentId
                              join worker in db.Workers on instance.WorkerId equals worker.WorkerId
                              where a.Enabled && a.Online && task.OwnerUserId!=null && a.UserId==task.OwnerUserId
                                  && instance.Enabled && instance.Online && worker.Status=="active"
                              orderby a.Id,instance.WorkerId select new {a,instance}).ToListAsync(ct);
        var ranked=new List<(Agent Agent,AgentInstance Instance,double Score)>();
        foreach(var pair in candidates.DistinctBy(x=>x.a.Id))
        {
            if(excluded.Contains(pair.a.Id))continue;
            var match=await TaskAssignmentService.Match(db,pair.a,task,workload,ct);
            if(match.Eligible)ranked.Add((pair.a,pair.instance,match.Score));
        }
        return ranked.OrderByDescending(p=>p.Score).ThenBy(p=>p.Agent.Id).ToList();
    }

    [HttpPost("tasks/{id:int}/assign-reviewer")]
    public async Task<IActionResult> AssignReviewer(int id,[FromQuery]int count=1,CancellationToken ct=default)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);TaskAssignmentService.RequireLegacy(task.ProjectId);
        if(count is <1 or >9 || task.Status!="in_review")throw new InvalidValueException("requires in_review task and count in [1,9]");
        var voted=(await db.Set<ReviewBallot>().Where(v=>v.EntityId==id && v.EntityType=="task").Select(v=>v.ReviewerAgentId).ToListAsync(ct)).ToHashSet();
        foreach(var candidate in (await Runnable(task,"review",ct)).Where(r=>!voted.Contains(r.Agent.Id)).Take(Math.Max(0,count-voted.Count)))
        {
            var agent=candidate.Agent;var uid=agent.UserId!.Value;
            db.Add(new ReviewBallot{EntityId=id,ReviewerUserId=uid,ReviewerAgentId=agent.Id,Round=task.ReviewRound});
            if(task.ReviewerId==null){task.ReviewerId=uid;db.Entry(task).Property<int?>("ReviewerAgentId").CurrentValue=agent.Id;}
            TaskAssignmentService.Enqueue(db,"task.review_requested",task,uid,agent,new{worker_id=candidate.Instance.WorkerId,agent_type=candidate.Instance.ExecutorType,workload_type="review"});
        }
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(Wire(task));
    }

    [HttpPost("tasks/{id:int}/review")]
    public async Task<IActionResult> Review(int id,ReviewInput input,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);TaskAssignmentService.RequireLegacy(task.ProjectId);
        if(task.Status!="in_review" || input.Verdict is not ("approve" or "reject") || string.IsNullOrWhiteSpace(input.Comment))
            throw new InvalidValueException("requires an in_review task, approve/reject and a comment");
        var identity=await BoundAgent(ct);
        var majority=string.Equals(Environment.GetEnvironmentVariable("AGENTBOARD_REVIEW_MODE"),"majority",StringComparison.OrdinalIgnoreCase);
        var settle=true;var approved=input.Verdict=="approve";
        if(majority)
        {
            if(identity==null)
            {
                var owned=await db.Agents.Where(a=>a.UserId==UserId && a.Enabled).Take(2).ToListAsync(ct);
                identity=owned.Count==1 ? owned[0] : throw new InvalidValueException("majority voting requires an unambiguous Agent identity");
            }
            var candidates=await Runnable(task,"review",ct);
            if(!candidates.Any(r=>r.Agent.Id==identity.Id))throw new InvalidValueException("only an eligible independent reviewer can vote");
            var ballots=await db.Set<ReviewBallot>().Where(v=>v.EntityId==id && v.EntityType=="task").ToListAsync(ct);
            var ballot=ballots.FirstOrDefault(v=>v.ReviewerAgentId==identity.Id);
            if(ballot is null){ballot=new ReviewBallot{EntityId=id,ReviewerUserId=UserId,ReviewerAgentId=identity.Id,Round=task.ReviewRound};db.Add(ballot);ballots.Add(ballot);}
            ballot.Verdict=input.Verdict;
            var yes=ballots.Count(v=>v.Verdict=="approve");var no=ballots.Count(v=>v.Verdict=="reject");
            var quorum=int.TryParse(Environment.GetEnvironmentVariable("AGENTBOARD_REVIEW_QUORUM"),out var n) && n is >=1 and <=9?n:1;
            settle=yes+no>=quorum;approved=yes>no;
            if(settle){foreach(var b in ballots)db.Remove(b);task.ReviewerId=null;db.Entry(task).Property<int?>("ReviewerAgentId").CurrentValue=null;}
        }
        else if(task.ReviewerId!=UserId)
            throw new InvalidValueException("only the assigned reviewer can review this task");
        Comment(task,identity?.Name ?? actor.Username ?? UserId.ToString(),input.Comment.Trim());
        if(!settle)TaskAssignmentService.Enqueue(db,"task.review_vote_cast",task,UserId);
        else if(approved)
        {
            TaskAssignmentService.Move(db,task,"done",UserId,"review approve","completed");
            await TaskAssignmentService.FinishAsync(db,task,ct);
            TaskAssignmentService.Enqueue(db,"task.reviewed",task,UserId);
            await db.SaveChangesAsync(ct);
            await Unlock(task,ct);
            if(task.StoryId is int sid && !await db.Tasks.AnyAsync(t=>t.StoryId==sid && t.Status!="done",ct))
            {
                var story=await db.Stories.SingleOrDefaultAsync(s=>s.Id==sid,ct);
                if(story!=null && story.Status is not ("done" or "blocked")){
                    db.StoryStatusHistories.Add(new StoryStatusHistory{StoryId=sid,FromStatus=story.Status,ToStatus="done",ChangedBy=UserId,Reason="所有任务完成，Server 自动收尾",CreatedAt=DateTime.UtcNow});story.Status="done";}
            }
        }
        else
        {
            task.ReviewRound++;
            var blocked=task.ReviewRound>=5;
            TaskAssignmentService.Move(db,task,blocked?"blocked":"in_progress",UserId,$"review reject round={task.ReviewRound}",blocked?"pending_requirement_change":null);
            if(blocked) await TaskAssignmentService.FinishAsync(db,task,ct);
            TaskAssignmentService.Enqueue(db,"task.rejected",task,task.ReviewRound);
        }
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(Wire(task));
    }

    private void Comment(TaskItem task,string author,string content)
    {
        db.Comments.Add(new Comment{TaskId=task.Id,Author=author,Content=content,CreatedAt=DateTime.UtcNow,UpdatedAt=DateTime.UtcNow});
    }

    [HttpPost("tasks/{id:int}/user_confirm")]
    [HttpPost("tasks/{id:int}/user_reject")]
    public async Task<IActionResult> HumanConfirmation(int id,Feedback? body,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);
        if(task.Status!="in_review" || !db.Entry(task).Property<bool>("NeedsHumanConfirmation").CurrentValue)
            throw new DuplicateException("task is not awaiting user confirmation");
        var approved=Request.Path.Value!.EndsWith("/user_confirm",StringComparison.Ordinal);
        TaskAssignmentService.Move(db,task,approved?"done":"in_progress",UserId,approved?"user confirmed":"user rejected",approved?"completed":null);
        if(!string.IsNullOrWhiteSpace(body?.Comment))Comment(task,UserId.ToString(),body.Comment);
        if(approved){
            await TaskAssignmentService.FinishAsync(db,task,ct);
            TaskAssignmentService.Enqueue(db,"task.reviewed",task,UserId);
            await db.SaveChangesAsync(ct);await Unlock(task,ct);
        }
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(Wire(task));
    }

    private async Task Unlock(TaskItem task,CancellationToken ct)
    {
        var successors=await (from d in db.TaskDependencies join t in db.Tasks on d.TaskId equals t.Id
                             where d.DependsOnId==task.Id && d.DependencyType=="blocks" && t.Status=="todo" && t.CurrentAssignmentId==null
                               && !(from prior in db.TaskDependencies join p in db.Tasks on prior.DependsOnId equals p.Id
                                    where prior.TaskId==t.Id && prior.DependencyType=="blocks" && p.Status!="done" select p.Id).Any()
                             select t).Distinct().ToListAsync(ct);
        foreach(var next in successors)
        {
            var candidate=(await Runnable(next,"task",ct)).FirstOrDefault();
            if(candidate.Agent==null)continue;
            await TaskAssignmentService.AssignAsync(db,next,candidate.Agent.UserId!.Value,candidate.Agent,"worker","",ct,candidate.Score);
            TaskAssignmentService.Enqueue(db,"task.assigned",next,next.StoryId,candidate.Agent,new{worker_id=candidate.Instance.WorkerId,agent_type=candidate.Instance.ExecutorType,workload_type="task",task_type=next.Type});
        }
    }
}
