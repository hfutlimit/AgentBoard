using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

internal static class TicketExecution
{
    public static async Task<object> Execute(AppDbContext db, Proposal p, ConversionRequest request, CancellationToken ct)
    {
        if (request.Status == "done") return await Result(db,p,request,ct);
        if (request.Status == "processing") throw new TicketBusyException();
        if (request.Status != "pending" || p.Status != "ticket_preparing") throw new InvalidValueException("工单请求当前无法执行");

        var now = DateTime.UtcNow;
        var description = string.IsNullOrWhiteSpace(p.ConvergedSpec) ? p.Content : p.ConvergedSpec;
        if (request.Type == "auto_story")
        {
            var epicId = request.ParentEpicId ?? throw new InvalidValueException("自动转换需要目标 Epic");
            var (story,tasks) = await ProposalGraph.Materialize(db,p,epicId,request.Title,true,ct);
            db.StoryStatusHistories.Add(new StoryStatusHistory { StoryId = story.Id, FromStatus="backlog",
                ToStatus="confirmed", Reason="提案自动确认", CreatedAt=now });
            request.ResolvedType = "story";
            request.TicketId = p.TicketId = story.Id;
            p.TicketType = "story";
            request.Status = "done";
            request.UpdatedAt = now;
            ProposalDispatch.Workflow(db,"story.confirmed","story",story.Id,story.EpicId);
            ProposalDispatch.Workflow(db,"proposal.ticket_created","proposal",p.Id,request.Id);
            await db.SaveChangesAsync(ct);
            return new {proposal=p, request, ticket=story, dispatched_task_ids=Array.Empty<int>(),
                deferred_task_ids=tasks.Where(t=>t.Type=="design").Select(t=>t.Id)};
        }
        var type = string.IsNullOrEmpty(request.ResolvedType) ? request.Type : request.ResolvedType;
        Entity ticket = type switch
        {
            "epic" => new Epic {ProjectId=p.ProjectId, Title=request.Title, Description=description, CreatedAt=now},
            "story" => new Story {EpicId=request.ParentEpicId!.Value, Title=request.Title, Description=description, CreatedAt=now},
            "task" or "bug" => new TaskItem {ProjectId=p.ProjectId, StoryId=request.ParentStoryId, Title=request.Title,
                Description=description, Type=type=="task" ? "dev":"bug", CreatedAt=now, UpdatedAt=now, OwnerUserId=p.AuthorId, CreatedByUserId=p.AuthorId},
            _ => throw new InvalidValueException("工单类型无效")
        };
        db.Add(ticket);
        await db.SaveChangesAsync(ct);
        if (ticket is Story newStory)
        {
            p.StoryId = newStory.Id;
            var children = new[] { ("design","设计："), ("dev","实现：") }.Select(pair => new TaskItem
            {
                Title=(pair.Item2+newStory.Title)[..Math.Min(300,(pair.Item2+newStory.Title).Length)], Type=pair.Item1,
                StoryId=newStory.Id, ProjectId=p.ProjectId, OwnerUserId=p.AuthorId, CreatedByUserId=p.AuthorId, CreatedAt=now, UpdatedAt=now
            }).ToArray();
            db.AddRange(children);
            await db.SaveChangesAsync(ct);
            db.Add(new TaskDependency {TaskId=children[1].Id,DependsOnId=children[0].Id,DependencyType="blocks",CreatedAt=now});
        }
        request.TicketId = p.TicketId = ticket.Id;
        p.TicketType = type;
        request.Status = "done";
        request.UpdatedAt = now;
        ProposalWorkflow.Move(p,"ticket_created");
        ProposalDispatch.Workflow(db,"proposal.ticket_created","proposal",p.Id,request.Id);
        await db.SaveChangesAsync(ct);
        return new {request, proposal=p, ticket};
    }

    private static async Task<object> Result(AppDbContext db, Proposal p, ConversionRequest r, CancellationToken ct)
    {
        var type=string.IsNullOrEmpty(r.ResolvedType) ? r.Type : r.ResolvedType;
        object? ticket = type switch
        {
            "epic" => await db.Epics.FirstOrDefaultAsync(e=>e.Id==r.TicketId,ct),
            "story" => await db.Stories.FirstOrDefaultAsync(s=>s.Id==r.TicketId,ct),
            _ => await db.Tasks.FirstOrDefaultAsync(t=>t.Id==r.TicketId,ct)
        };
        return new {request=r,proposal=p,ticket};
    }
}
internal sealed class TicketBusyException : Exception { }
