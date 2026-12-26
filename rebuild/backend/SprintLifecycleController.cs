using AgentBoard.Application.Abstractions;
using AgentBoard.Rebuild.Assignments;
using AgentBoard.Application.Board.Dtos;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/sprints/{id:int}")]
public sealed class SprintLifecycleController(AppDbContext db, IProjectAccessService access, ICurrentUser actor) : ControllerBase
{
    [HttpPost("activate")]
    public async Task<IActionResult> Activate(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sprint = await Find(id, ct);
        if (sprint.Status == "completed") throw new InvalidValueException("cannot activate a completed sprint");
        await db.Sprints.Where(s => s.ProjectId == sprint.ProjectId && s.Id != id && s.Status == "active")
            .ExecuteUpdateAsync(p => p.SetProperty(s => s.Status, "planning"), ct);
        sprint.Status = "active";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Wire(sprint));
    }

    [HttpPost("complete")]
    public async Task<IActionResult> Complete(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sprint = await Find(id, ct);
        if (sprint.Status == "completed") throw new InvalidValueException("sprint is already completed");
        var now = DateTime.UtcNow;
        var unfinished = await db.Tasks.Where(t => t.SprintId == id && t.Status != "done").ToListAsync(ct);
        foreach (var task in unfinished)
        {
            if (task.Status != "todo")
                db.TaskStatusHistories.Add(new TaskStatusHistory
                {
                    TaskId = task.Id, FromStatus = task.Status, ToStatus = "todo",
                    ChangedBy = actor.UserId, Reason = $"sprint {id} completed", CreatedAt = now
                });
            await TaskAssignmentService.ReleaseAsync(db, task, ct);
            task.SprintId = null;
            task.Status = "todo";
            task.PreviousStatus = task.StatusReason = null;
            task.UpdatedAt = now;
        }
        sprint.Status = "completed";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Wire(sprint));
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sprint = await Find(id, ct);
        if (sprint.Status == "active") throw new InvalidValueException("cannot delete an active sprint");
        await db.Tasks.Where(t => t.SprintId == id).ExecuteUpdateAsync(p => p.SetProperty(t => t.SprintId, (int?)null), ct);
        db.Sprints.Remove(sprint);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }
    private async Task<Sprint> Find(int id, CancellationToken ct)
    {
        var sprint = await db.Sprints.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("sprint not found");
        await access.RequireProjectWriteAsync(sprint.ProjectId, ct);
        return sprint;
    }
    private static SprintDto Wire(Sprint s) => new(s.Id, s.ProjectId, s.Title, s.Goal, s.Status, s.StartDate, s.EndDate, s.CreatedAt);
}
