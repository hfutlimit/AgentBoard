using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Collaboration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/search")]
public sealed class WorkspaceSearchController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private IQueryable<int> Projects(int? pid) => db.Projects.Where(p => (!pid.HasValue || p.Id == pid) &&
        (actor.IsAdmin || db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId))).Select(p => p.Id);

    [HttpGet("epics")]
    public async Task<IActionResult> Epics([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await db.Epics.Where(e => projects.Contains(e.ProjectId) && (e.Title.Contains(q) || e.Description.Contains(q)))
            .OrderByDescending(e => e.Id).Take(limit).Select(e => new { e.Id, e.ProjectId, e.Title, e.Description, e.Status, e.CreatedAt }).ToListAsync(ct));
    }

    [HttpGet("stories")]
    public async Task<IActionResult> Stories([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await (from s in db.Stories
                         join e in db.Epics on s.EpicId equals e.Id
                         where projects.Contains(e.ProjectId) && (s.Title.Contains(q) || s.Description.Contains(q))
                         orderby s.Id descending
                         select new { s.Id, s.EpicId, e.ProjectId, s.Title, s.Description, s.Status, s.InKanban, s.CreatedAt }).Take(limit).ToListAsync(ct));
    }

    [HttpGet("tickets")]
    public async Task<IActionResult> Tickets([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var visible = Projects(pid);
        var rows = from request in db.Set<ConversionRequest>()
                   join proposal in db.Set<Proposal>() on request.ProposalId equals proposal.Id
                   where visible.Contains(proposal.ProjectId) && (request.Title.Contains(q) || request.Type.Contains(q) || proposal.Title.Contains(q))
                   orderby request.UpdatedAt descending, request.Id descending
                   select new
                   {
                       request.Id,
                       request.ProposalId,
                       proposal.ProjectId,
                       request.Type,
                       request.ResolvedType,
                       request.ParentEpicId,
                       request.ParentStoryId,
                       request.Title,
                       request.Status,
                       request.TicketId,
                       request.Error,
                       request.CreatedAt,
                       request.UpdatedAt
                   };
        return Ok(await rows.Take(limit).ToListAsync(ct));
    }

    [HttpGet("sprints")]
    public async Task<IActionResult> Sprints([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await db.Sprints.Where(s => projects.Contains(s.ProjectId) && (s.Title.Contains(q) || s.Goal.Contains(q)))
            .OrderByDescending(s => s.Id).Take(limit).Select(s => new { s.Id, s.ProjectId, s.Title, s.Goal, s.Status, s.CreatedAt }).ToListAsync(ct));
    }

    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications([MinLength(1)] string q, CancellationToken ct, [Range(1, 50)] int limit = 20) =>
        Ok(await db.Notifications.Where(n => n.UserId == actor.UserId && (n.Title.Contains(q) || n.Content.Contains(q)))
            .OrderByDescending(n => n.Id).Take(limit).Select(n => new { n.Id, n.UserId, n.Title, n.Content, n.Type, n.Link, n.IsRead, n.CreatedAt }).ToListAsync(ct));

    [HttpGet("agents")]
    public async Task<IActionResult> Agents([MinLength(1)] string q, CancellationToken ct, [Range(1, 50)] int limit = 20) =>
        Ok(await db.Agents.Where(a => a.Name.Contains(q) || a.AgentId.Contains(q)).OrderBy(a => a.Id).Take(limit)
            .Select(a => new { a.Id, a.AgentId, a.Name, a.Online, a.Enabled, a.Model, a.Roles }).ToListAsync(ct));

    [HttpGet("proposals")]
    public async Task<IActionResult> Proposals([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await db.Set<Proposal>().Where(p => projects.Contains(p.ProjectId) && (p.Title.Contains(q) || p.Content.Contains(q)))
            .OrderByDescending(p => p.Id).Take(limit).Select(p => new { p.Id, p.ProjectId, p.Title, p.Status, p.CurrentRound, p.CreatedAt }).ToListAsync(ct));
    }

    [HttpGet("schedules")]
    public async Task<IActionResult> Schedules([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await db.AgentSchedules.Where(s => projects.Contains(s.ProjectId) && s.Title.Contains(q)).OrderByDescending(s => s.Id)
            .Take(limit).Select(s => new { s.Id, s.ProjectId, s.Title, s.ScheduleType, s.CronExpr, s.Enabled, s.Agent, s.CreatedAt }).ToListAsync(ct));
    }

    [HttpGet("runs")]
    public async Task<IActionResult> Runs([MinLength(1)] string q, [FromQuery(Name = "project_id")] int? pid,
        CancellationToken ct, [Range(1, 50)] int limit = 20)
    {
        var projects = Projects(pid);
        return Ok(await (from r in db.AgentRuns
                         join s in db.AgentSchedules on r.ScheduleId equals s.Id
                         where projects.Contains(s.ProjectId) && (s.Title.Contains(q) || r.Status.Contains(q) || (r.Summary != null && r.Summary.Contains(q)))
                         orderby r.Id descending
                         select new { r.Id, r.ScheduleId, schedule_title = s.Title, s.ProjectId, r.TaskId, r.Status, r.Summary, r.CreatedAt }).Take(limit).ToListAsync(ct));
    }
}
