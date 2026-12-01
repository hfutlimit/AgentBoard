using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Assignments;

[ApiController,Route("api")]
public sealed partial class AssignmentController(AppDbContext db,IProjectAccessService access,ICurrentUser actor) : ControllerBase
{
    public sealed record ClaimInput(string? Agent);
    public sealed record TransferInput([Range(1,int.MaxValue)] int NewOwnerUserId);
    public sealed record Feedback(string? Comment);
    public sealed record ReviewInput([Required] string Verdict,[Required,StringLength(2000)] string Comment);

    private int UserId=>actor.UserId??throw new UnauthorizedException();

    private async Task<Agent?> BoundAgent(CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirst("api_key_id")?.Value,out var keyId)) return null;
        var registryId=await db.ApiKeys.Where(k=>k.Id==keyId && k.Enabled && k.UserId==UserId).Select(k=>k.AgentRegistryId).SingleOrDefaultAsync(ct);
        if(registryId is null)return null;
        return await db.Agents.SingleOrDefaultAsync(a=>a.Id==registryId && a.UserId==UserId && a.Enabled,ct)
            ?? throw new ForbiddenException("bound agent is disabled or does not belong to this account");
    }

    private async Task<TaskItem> TaskForWrite(int id,CancellationToken ct)
    {
        await access.RequireTaskWriteAsync(id,ct);
        return await db.Tasks.SingleOrDefaultAsync(t=>t.Id==id,ct) ?? throw new NotFoundException("task",id);
    }
    private async Task<Story> StoryForWrite(int id,CancellationToken ct)
    {
        await access.RequireStoryWriteAsync(id,ct);
        return await db.Stories.SingleOrDefaultAsync(t=>t.Id==id,ct) ?? throw new NotFoundException("story",id);
    }
    private Dictionary<string,object?> Wire(TaskItem task)
    {
        var value=BoardController.Wire(task);
        foreach(var name in new[]{"ClaimedBy","ClaimedAt","NeedsHumanConfirmation","ReviewerAgentId"})
            value[System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name)]=db.Entry(task).Property(name).CurrentValue;
        return value;
    }
    private object StoryWire(Story s,int? previous=null)=>new{s.Id,s.EpicId,s.Title,s.Description,s.Status,s.NeedsDesign,s.InKanban,s.ReviewRound,s.ReviewerId,s.CreatedAt,
        owner_user_id=db.Entry(s).Property<int?>("OwnerUserId").CurrentValue,created_by_user_id=db.Entry(s).Property<int?>("CreatedByUserId").CurrentValue,
        claimed_at=db.Entry(s).Property<DateTime?>("ClaimedAt").CurrentValue,claimed_by=db.Entry(s).Property<string?>("ClaimedBy").CurrentValue,previous_owner_user_id=previous};

    [HttpPost("tasks/{id:int}/claim")]
    public async Task<IActionResult> Claim(int id,ClaimInput? body,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);
        await TaskAssignmentService.AssignAsync(db,task,UserId,await BoundAgent(ct),"claim",body?.Agent??"worker",ct);
        await transaction.CommitAsync(ct);
        return Ok(Wire(task));
    }

    [HttpPost("tasks/{id:int}/apply")]
    public async Task<IActionResult> Apply(int id,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);
        var agent=await BoundAgent(ct)??throw new InvalidValueException("application requires an Agent-scoped API key");
        CheckOpenApplication(task);
        if(task.OwnerUserId!=agent.UserId) throw new ForbiddenException("task requires an agent of its current owner");
        var match=await TaskAssignmentService.Match(db,agent,task,"developer",ct);
        if(!match.Eligible) throw new DuplicateException("agent lacks required capabilities");
        var application=await db.Set<WorkApplication>().SingleOrDefaultAsync(a=>a.TaskId==id && a.AgentRegistryId==agent.Id,ct);
        if(application is null){application=new WorkApplication{TaskId=id,AgentRegistryId=agent.Id,UserId=UserId};db.Add(application);}
        application.Reason=match.Reason;application.Score=match.Score;application.Status="pending";application.ResolvedAt=null;
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(application);
    }

    private static void CheckOpenApplication(TaskItem task)
    {
        if(task.AssignmentMode!="arbitrated" || task.Status!="todo" || task.CurrentAssignmentId!=null)
            throw new DuplicateException("task is not open for arbitration");
    }

    [HttpPost("tasks/{id:int}/arbitrate")]
    public async Task<IActionResult> Arbitrate(int id,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var task=await TaskForWrite(id,ct);
        await access.RequireProjectOwnerAsync(task.ProjectId,ct);
        CheckOpenApplication(task);
        var applications=await db.Set<WorkApplication>().Where(a=>a.TaskId==id && a.Status=="pending").ToListAsync(ct);
        var agents=await db.Agents.Where(a=>a.UserId==task.OwnerUserId && a.Enabled).ToDictionaryAsync(a=>a.Id,ct);
        var eligible=new List<(WorkApplication Application,Agent Agent)>();
        foreach(var app in applications)
        {
            if(agents.TryGetValue(app.AgentRegistryId,out var agent))
            {
                var match=await TaskAssignmentService.Match(db,agent,task,"developer",ct);app.Score=match.Score;app.Reason=match.Reason;
                if(match.Eligible){eligible.Add((app,agent));continue;}
            }
            app.Status="rejected";app.ResolvedAt=DateTime.UtcNow;
        }
        if(eligible.Count==0){await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);throw new DuplicateException("task has no eligible pending applications");}
        var (winner,selected)=eligible.OrderByDescending(e=>e.Application.Score).ThenBy(e=>e.Agent.Id).First();
        var assignment=await TaskAssignmentService.AssignAsync(db,task,winner.UserId,selected,"arbitration","",ct,winner.Score,winner.Reason);
        foreach(var entry in eligible){entry.Application.Status=entry.Application==winner?"accepted":"rejected";entry.Application.ResolvedAt=DateTime.UtcNow;}
        TaskAssignmentService.Enqueue(db,"task.assigned",task,task.StoryId,selected,new{task_type=task.Type});
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);
        return Ok(new{task=Wire(task),assignment,application=winner});
    }

    [HttpPost("tasks/{id:int}/transfer")]
    [HttpPost("stories/{id:int}/transfer")]
    public async Task<IActionResult> Transfer(int id,TransferInput input,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var isTask=Request.Path.StartsWithSegments("/api/tasks");
        var task=isTask?await TaskForWrite(id,ct):null;
        var story=isTask?null:await StoryForWrite(id,ct);
        var project=task?.ProjectId ?? await db.Epics.Where(e=>e.Id==story!.EpicId).Select(e=>e.ProjectId).SingleAsync(ct);
        var old=task is null?db.Entry(story!).Property<int?>("OwnerUserId").CurrentValue:task.OwnerUserId;
        if(old!=UserId && !actor.IsAdmin) await access.RequireProjectOwnerAsync(project,ct);
        if(!await db.ProjectMembers.AnyAsync(m=>m.ProjectId==project && m.UserId==input.NewOwnerUserId,ct))
            throw new InvalidValueException("new owner must be a project member");
        if(task!=null)task.OwnerUserId=input.NewOwnerUserId;else db.Entry(story!).Property<int?>("OwnerUserId").CurrentValue=input.NewOwnerUserId;
        var name=isTask?"task":"story";
        db.Add(new WorkTransfer{EntityType=name,EntityId=id,ProjectId=project,ChangedByUserId=UserId,FromOwnerUserId=old,ToOwnerUserId=input.NewOwnerUserId,Reason="transfer_"+name});
        db.Notifications.Add(new Notification{UserId=input.NewOwnerUserId,Type="owner_transferred",Title="工作项已移交给你",Content=task?.Title??story!.Title,Link="/"+name+"/"+id,CreatedAt=DateTime.UtcNow});
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);
        if(task is null)return Ok(StoryWire(story!,old));
        var value=Wire(task);value["previous_owner_user_id"]=old;return Ok(value);
    }

    [HttpPost("stories/{id:int}/claim")]
    [HttpPost("stories/{id:int}/unclaim")]
    public async Task<IActionResult> ClaimStory(int id,ClaimInput? body,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var story=await StoryForWrite(id,ct);
        var project=await db.Epics.Where(e=>e.Id==story.EpicId).Select(e=>e.ProjectId).SingleAsync(ct);
        TaskAssignmentService.RequireLegacy(project);
        var claim=Request.Path.Value!.EndsWith("/claim",StringComparison.Ordinal);
        var expected=claim?"confirmed":"todo";var next=claim?"todo":"confirmed";
        if(story.Status!=expected)throw new DuplicateException($"story is {story.Status}; expected {expected}");
        story.Status=next;
        var lease=body?.Agent??"worker";
        db.Entry(story).Property<string?>("ClaimedBy").CurrentValue=claim?lease[..Math.Min(100,lease.Length)]:null;
        db.Entry(story).Property<DateTime?>("ClaimedAt").CurrentValue=claim?DateTime.UtcNow:null;
        db.StoryStatusHistories.Add(new StoryStatusHistory{StoryId=id,FromStatus=expected,ToStatus=next,ChangedBy=UserId,Reason=claim?"Worker 竞争认领":"Worker 交接/失败回退",CreatedAt=DateTime.UtcNow});
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);return Ok(StoryWire(story));
    }

    [HttpPost("stories/{id:int}/review")]
    [HttpPost("stories/{id:int}/assign-reviewer")]
    public async Task<IActionResult> RetiredStoryReview(int id,CancellationToken ct)
    {
        await access.RequireStoryWriteAsync(id,ct);
        throw new InvalidValueException("Story 评审已下线：评审在 Task 层进行（design 评审 / 实现评审）");
    }
}
