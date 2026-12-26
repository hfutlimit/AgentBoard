using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/admin/reporting")]
public sealed class AdminReportingController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        if (!actor.IsAdmin) return ForbidAccess();
        var users = await db.Users.GroupBy(_ => 1)
            .Select(g => new { total = g.Count(), administrators = g.Count(u => u.IsAdmin) })
            .SingleOrDefaultAsync(ct);
        var projects = await db.Projects.GroupBy(_ => 1)
            .Select(g => new { total = g.Count(), archived = g.Count(p => p.IsArchived) })
            .SingleOrDefaultAsync(ct);
        return Ok(new
        {
            users = users?.total ?? 0,
            administrators = users?.administrators ?? 0,
            projects = projects?.total ?? 0,
            archived_projects = projects?.archived ?? 0
        });
    }

    [HttpGet("task-statistics")]
    public async Task<IActionResult> Statistics([FromQuery(Name = "project_id")] int? projectId, CancellationToken ct)
    {
        if (!actor.IsAdmin) return ForbidAccess();
        if (projectId.HasValue && !await db.Projects.AnyAsync(p => p.Id == projectId, ct))
            return NotFound(new { detail = "项目不存在" });

        var tasks = db.Tasks.AsNoTracking().AsQueryable();
        if (projectId.HasValue) tasks = tasks.Where(t => t.ProjectId == projectId);
        var totals = await tasks.GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, ct);

        // Each transition into done counts, including completion after a reopen.
        var now = DateTime.UtcNow;
        var since = now.AddDays(-30);
        var created = await tasks.Where(t => t.CreatedAt >= since && t.CreatedAt <= now)
            .GroupBy(t => t.CreatedAt.Date).OrderBy(g => g.Key)
            .Select(g => new DailyCount(g.Key, g.Count())).ToListAsync(ct);
        var done = await db.TaskStatusHistories
            .Where(h => h.ToStatus == "done" && h.FromStatus != "done" && h.CreatedAt >= since &&
                        h.CreatedAt <= now && tasks.Any(t => t.Id == h.TaskId))
            .GroupBy(h => h.CreatedAt.Date).OrderBy(g => g.Key)
            .Select(g => new DailyCount(g.Key, g.Count())).ToListAsync(ct);

        return Ok(new
        {
            total = totals.Values.Sum(),
            done = totals.GetValueOrDefault("done"),
            active = totals.GetValueOrDefault("in_progress") + totals.GetValueOrDefault("in_review"),
            backlog = totals.GetValueOrDefault("todo"),
            since,
            until = now,
            daily_created = created.Select(c => new { day = c.Day.ToString("yyyy-MM-dd"), c.Count }),
            daily_done = done.Select(c => new { day = c.Day.ToString("yyyy-MM-dd"), c.Count })
        });
    }

    private ObjectResult ForbidAccess() => StatusCode(403, new { detail = "需要管理员权限" });
    private sealed record DailyCount(DateTime Day, int Count);
}
