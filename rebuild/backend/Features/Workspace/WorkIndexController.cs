using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Workspace;

[ApiController, Route("api/work-items")]
public sealed class WorkIndexController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private IQueryable<TaskItem> Visible => db.Tasks.AsNoTracking().Where(t => actor.IsAdmin ||
        db.ProjectMembers.Any(m => m.ProjectId == t.ProjectId && m.UserId == actor.UserId));

    private IQueryable<TaskItem> Scope(IQueryable<TaskItem> tasks, string? queue, DateOnly? day)
    {
        if (day == DateOnly.MaxValue) throw new AgentBoard.Domain.Common.InvalidValueException("invalid day");
        var today = (day ?? DateOnly.FromDateTime(DateTime.UtcNow)).ToDateTime(TimeOnly.MinValue);
        var mine = tasks.Where(t => t.AssigneeId == actor.UserId && t.Status != "done");
        var waiting = TaskReadiness.Waiting(db);
        return queue switch
        {
            "mine" => mine,
            "active" => tasks.Where(t => t.Status == "in_progress"),
            "review" => tasks.Where(t => t.Status == "in_review"),
            "blocked" => tasks.Where(t => t.Status == "blocked"),
            "overdue" => mine.Where(t => t.DueDate < today),
            "due" => mine.Where(t => t.DueDate >= today && t.DueDate < today.AddDays(1)),
            "reviewer" => tasks.Where(t => t.Status == "in_review" && t.ReviewerId == actor.UserId),
            "ready" => mine.Where(t => t.Status == "todo" && !waiting.Contains(t.Id)),
            "waiting" => mine.Where(t => t.Status == "blocked" || waiting.Contains(t.Id)),
            null or "" => tasks,
            _ => throw new AgentBoard.Domain.Common.InvalidValueException("unknown work queue")
        };
    }

    [HttpGet("today-counts")]
    public async Task<IActionResult> Counts(CancellationToken ct, DateOnly? day = null)
    {
        var counts = new Dictionary<string, int>();
        foreach (var name in new[] { "overdue", "due", "reviewer", "ready", "waiting" })
            counts[name] = await Scope(Visible, name, day).CountAsync(ct);
        return Ok(counts);
    }

    [HttpGet("{kind}")]
    public async Task<IActionResult> List(string kind, CancellationToken ct, string? q = null, string? status = null,
        string? queue = null, DateOnly? day = null, [Range(0, int.MaxValue)] int offset = 0, [Range(1, 100)] int limit = 30)
    {
        var projects = db.Projects.AsNoTracking().Where(p => actor.IsAdmin ||
            db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId));
        var epics = from e in db.Epics
                    join p in projects on e.ProjectId equals p.Id
                    select new { e.Id, e.Title, e.Status, e.ProjectId, ProjectName = p.Name, ChangedAt = e.CreatedAt };
        var stories = from s in db.Stories
                      join e in epics on s.EpicId equals e.Id
                      select new { s.Id, s.Title, s.Status, e.ProjectId, e.ProjectName, ChangedAt = s.CreatedAt };
        if (kind is "tasks" or "bugs")
        {
            var filtered = from t in Scope(Visible, queue, day)
                           join p in db.Projects on t.ProjectId equals p.Id
                           where kind != "bugs" || t.Type == "bug"
                           select new { t.Id, t.Title, t.Status, t.ProjectId, ProjectName = p.Name,
                               ChangedAt = t.UpdatedAt, t.DueDate, t.Priority, t.StatusReason };
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim().ToLowerInvariant();
                filtered = filtered.Where(t => t.Title.ToLower().Contains(term) || t.ProjectName.ToLower().Contains(term));
            }
            if (!string.IsNullOrWhiteSpace(status)) filtered = filtered.Where(t => t.Status == status);
            var count = await filtered.CountAsync(ct);
            var page = await filtered.OrderByDescending(t => t.ChangedAt).ThenByDescending(t => t.Id)
                .Skip(offset).Take(limit).ToListAsync(ct);
            var blockers = await TaskReadiness.ForPage(db, page.Select(t => t.Id).ToArray(), ct);
            return Ok(new { total = count, items = page.Select(t => new
            {
                t.Id, t.Title, t.Status, t.ProjectId, t.ProjectName, t.ChangedAt, t.DueDate, t.Priority, t.StatusReason,
                blocked_by = blockers[t.Id].ToArray(), ready = !blockers.Contains(t.Id)
            }) });
        }
        if (kind is not ("epics" or "stories")) return NotFound();
        var rows = kind == "epics" ? epics : stories;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            rows = rows.Where(r => r.Title.ToLower().Contains(term) || r.ProjectName.ToLower().Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(r => r.Status == status);
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(r => r.ChangedAt).ThenByDescending(r => r.Id).Skip(offset).Take(limit).ToListAsync(ct);
        return Ok(new { items, total });
    }
}
