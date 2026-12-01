using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Workspace;

[ApiController, Route("api/projects/center")]
public sealed class ProjectCenterController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        CancellationToken ct,
        string scope = "active",
        string sort = "recent",
        string? q = null,
        [FromQuery] int[]? ids = null,
        [FromQuery(Name = "include_archived")] bool? includeArchived = null,
        [Range(1, 200)] int limit = 100,
        [Range(0, int.MaxValue)] int offset = 0)
    {
        if (scope is not ("active" or "archived" or "all" or "mine" or "created") ||
            sort is not ("recent" or "tasks" or "name" or "created"))
            return UnprocessableEntity(new { detail = "Unknown project scope or sort order" });

        var memberships = db.ProjectMembers.Where(m => m.UserId == actor.UserId);
        var projects = db.Projects.AsNoTracking();
        if (!actor.IsAdmin || scope == "mine" || scope == "created")
            projects = projects.Where(p => memberships.Any(m => m.ProjectId == p.Id));
        if (scope == "created")
            projects = projects.Where(p => memberships.Any(m => m.ProjectId == p.Id && m.Role == "owner"));
        if (scope == "active" || (scope == "all" && includeArchived == false))
            projects = projects.Where(p => !p.IsArchived);
        if (scope == "archived")
            projects = projects.Where(p => p.IsArchived);
        if (ids is { Length: > 0 }) projects = projects.Where(p => ids.Contains(p.Id));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            projects = projects.Where(p => p.Name.ToLower().Contains(term) || p.Description.ToLower().Contains(term) ||
                (p.Key != null && p.Key.ToLower().Contains(term)));
        }
        var total = await projects.CountAsync(ct);
        if (total == 0) return Ok(new { items = Array.Empty<object>(), total });

        // Select, order and page inside the database. A project's activity can originate in three tables.
        var events = db.Tasks.Select(t => new { t.ProjectId, At = t.UpdatedAt })
            .Concat(db.Epics.Select(e => new { e.ProjectId, At = e.CreatedAt }))
            .Concat(from s in db.Stories
                    join e in db.Epics on s.EpicId equals e.Id
                    select new { e.ProjectId, At = s.CreatedAt });
        var activity = from ev in events
                       where projects.Select(p => p.Id).Contains(ev.ProjectId)
                       group ev by ev.ProjectId into perProject
                       select new { Id = perProject.Key, At = (DateTime?)perProject.Max(x => x.At) };
        var rows = from p in projects
                   join a in activity on p.Id equals a.Id into activityRows
                   from a in activityRows.DefaultIfEmpty()
                   select new
                   {
                       p.Id,
                       p.Name,
                       p.Key,
                       p.Description,
                       p.CreatedAt,
                       p.IsPrivate,
                       p.IsArchived,
                       p.ArchivedAt,
                       p.ArchivedBy,
                       LastActivityAt = a.At,
                       TaskCount = db.Tasks.Count(t => t.ProjectId == p.Id),
                       TaskDone = db.Tasks.Count(t => t.ProjectId == p.Id && t.Status == "done"),
                       MemberCount = db.ProjectMembers.Count(m => m.ProjectId == p.Id),
                       CanManage = actor.IsAdmin || memberships.Any(m => m.ProjectId == p.Id && m.Role == "owner")
                   };
        var sorted = sort switch
        {
            "tasks" => rows.OrderByDescending(p => p.TaskCount).ThenByDescending(p => p.IsArchived).ThenBy(p => p.Id),
            "name" => rows.OrderBy(p => p.Name.ToLower()).ThenBy(p => p.Id),
            "created" => rows.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id),
            _ => rows.OrderByDescending(p => p.LastActivityAt).ThenByDescending(p => p.Id)
        };
        return Ok(new { items = await sorted.Skip(offset).Take(limit).ToListAsync(ct), total });
    }
}
