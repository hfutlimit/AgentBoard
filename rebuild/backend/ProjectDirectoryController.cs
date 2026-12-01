using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api")]
public sealed class ProjectDirectoryController(AppDbContext db, ICurrentUser actor, IProjectAccessService access) : ControllerBase
{
    public sealed record Selection(int[] Ids);

    [HttpGet("projects")]
    public async Task<IActionResult> List(CancellationToken ct, [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0,
        [FromQuery(Name = "include_archived")] bool archived = false)
    {
        var rows = db.Projects.Where(p => (archived || !p.IsArchived) && (actor.IsAdmin ||
            db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId)));
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(p => p.Id).Skip(offset).Take(limit).Select(p =>
            new { p.Id, p.Name, p.Key, p.Description, p.IsPrivate, p.IsArchived, p.ArchivedAt, p.ArchivedBy, p.CreatedAt }).ToListAsync(ct);
        return Ok(new { items, total });
    }
    [HttpGet("users/me/projects")]
    public async Task<IActionResult> Mine(CancellationToken ct, [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0, string? role = null)
    {
        if (role is not (null or "owner" or "member")) return UnprocessableEntity(new { detail = "role must be owner or member" });
        var rows = from p in db.Projects
                   join m in db.ProjectMembers on p.Id equals m.ProjectId
                   where m.UserId == actor.UserId && (role == null || m.Role == role)
                   orderby p.Id descending
                   select new { p.Id, p.Name, p.Key, p.Description, p.IsPrivate, p.IsArchived, p.ArchivedAt, p.ArchivedBy, p.CreatedAt, membership_role = m.Role };
        return Ok(new { items = await rows.Skip(offset).Take(limit).ToListAsync(ct), total = await rows.CountAsync(ct) });
    }
    [HttpPost("projects/{id:int}/archive"), HttpPost("projects/{id:int}/unarchive")]
    public async Task<IActionResult> Archive(int id, CancellationToken ct)
    {
        var archive = Request.Path.Value!.EndsWith("/archive", StringComparison.OrdinalIgnoreCase);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.RequireProjectOwnerAsync(id, ct);
        await Apply([id], archive, ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true, is_archived = archive });
    }
    [HttpPost("projects/bulk-archive"), HttpPost("projects/bulk-unarchive")]
    public async Task<IActionResult> Bulk(Selection body, CancellationToken ct)
    {
        var archive = Request.Path.Value!.EndsWith("bulk-archive", StringComparison.OrdinalIgnoreCase);
        var ids = body.Ids.Distinct().ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!actor.IsAdmin && await db.ProjectMembers.CountAsync(m => ids.Contains(m.ProjectId) && m.UserId == actor.UserId && m.Role == "owner", ct) != ids.Length)
            throw new ForbiddenException("owner permission required for all selected projects");
        var changed = await Apply(ids, archive, ct);
        await tx.CommitAsync(ct);
        return archive ? Ok(new { ok = true, archived = changed }) : Ok(new { ok = true, unarchived = changed });
    }
    private Task<int> Apply(int[] ids, bool archive, CancellationToken ct)
    {
        var now = archive ? DateTime.UtcNow : (DateTime?)null;
        var by = archive ? actor.UserId : null;
        return db.Projects.Where(p => ids.Contains(p.Id) && p.IsArchived != archive).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.IsArchived, archive).SetProperty(p => p.ArchivedAt, now).SetProperty(p => p.ArchivedBy, by), ct);
    }
}
