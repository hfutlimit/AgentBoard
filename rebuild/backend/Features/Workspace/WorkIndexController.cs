using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Workspace;

[ApiController, Route("api/work-items")]
public sealed class WorkIndexController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    [HttpGet("{kind}")]
    public async Task<IActionResult> List(string kind, CancellationToken ct, string? q = null, string? status = null,
        [Range(0, int.MaxValue)] int offset = 0, [Range(1, 100)] int limit = 30)
    {
        var projects = db.Projects.AsNoTracking().Where(p => actor.IsAdmin ||
            db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId));
        var epics = from e in db.Epics
                    join p in projects on e.ProjectId equals p.Id
                    select new { e.Id, e.Title, e.Status, e.ProjectId, ProjectName = p.Name, ChangedAt = e.CreatedAt };
        var stories = from s in db.Stories
                      join e in epics on s.EpicId equals e.Id
                      select new { s.Id, s.Title, s.Status, e.ProjectId, e.ProjectName, ChangedAt = s.CreatedAt };
        var tasks = from t in db.Tasks
                    join p in projects on t.ProjectId equals p.Id
                    where kind != "bugs" || t.Type == "bug"
                    select new { t.Id, t.Title, t.Status, t.ProjectId, ProjectName = p.Name, ChangedAt = t.UpdatedAt };
        if (kind is not ("epics" or "stories" or "tasks" or "bugs")) return NotFound();
        var rows = kind switch { "epics" => epics, "stories" => stories, _ => tasks };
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
