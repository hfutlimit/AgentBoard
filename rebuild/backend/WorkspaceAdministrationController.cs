using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api")]
public sealed class WorkspaceAdministrationController(AppDbContext db, ICurrentUser actor, IProjectAccessService access) : ControllerBase
{
    public sealed record HookInput(string? Name, string? Url, string? Secret, JsonElement Events, int? ProjectId, bool? Enabled);
    public sealed record RoleInput(bool IsAdmin);

    [HttpGet("admin/users")]
    public async Task<IActionResult> Users(CancellationToken ct, [Range(1, 200)] int limit = 50, [Range(0, int.MaxValue)] int offset = 0)
    {
        Admin();
        var items = await db.Users.OrderBy(u => u.Id).Skip(offset).Take(limit)
            .Select(u => new { u.Id, u.Username, u.DisplayName, u.Email, u.AvatarUrl, u.IsAdmin, u.CreatedAt, u.UpdatedAt }).ToListAsync(ct);
        return Ok(new { items, total = await db.Users.CountAsync(ct) });
    }
    [HttpPatch("admin/users/{id:int}")]
    public async Task<IActionResult> Role(int id, RoleInput body, CancellationToken ct)
    {
        Admin();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var u = await db.Users.FindAsync([id], ct) ?? throw new NotFoundException("user not found");
        u.SetAdminStatus(body.IsAdmin, DateTime.UtcNow, actor.UserId!.Value);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { u.Id, u.Username, u.DisplayName, u.Email, u.AvatarUrl, u.IsAdmin, u.CreatedAt, u.UpdatedAt });
    }
    [HttpGet("admin/projects")]
    public async Task<IActionResult> Projects(CancellationToken ct, [Range(1, 200)] int limit = 50, [Range(0, int.MaxValue)] int offset = 0)
    {
        Admin();
        var items = await db.Projects.OrderByDescending(p => p.Id).Skip(offset).Take(limit)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Key,
                p.Description,
                p.IsPrivate,
                p.IsArchived,
                p.ArchivedAt,
                p.CreatedAt,
                member_count = db.ProjectMembers.Count(m => m.ProjectId == p.Id)
            }).ToListAsync(ct);
        return Ok(new { items, total = await db.Projects.CountAsync(ct) });
    }
    [HttpGet("webhooks")]
    public async Task<IActionResult> Hooks([FromQuery(Name = "project_id")] int? project, CancellationToken ct)
    {
        await HookScope(project, ct);
        var rows = await db.WebhookConfigs.AsNoTracking().Where(h => project == null || h.ProjectId == project)
            .OrderByDescending(h => h.CreatedAt).ToListAsync(ct);
        return Ok(new { items = rows.Select(Hook) });
    }
    [HttpPost("webhooks")]
    public async Task<IActionResult> CreateHook([FromQuery(Name = "project_id")] int? project, HookInput body, CancellationToken ct)
    {
        project ??= body.ProjectId;
        await HookScope(project, ct);
        var row = new WebhookConfig { ProjectId = project, CreatedBy = actor.UserId, CreatedAt = DateTime.UtcNow };
        if (ChangeHook(row, body) is string error) return UnprocessableEntity(new { detail = error });
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, Hook(row));
    }
    [HttpPatch("webhooks/{id:int}")]
    public async Task<IActionResult> UpdateHook(int id, [FromQuery] bool? enabled,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] HookInput? body, CancellationToken ct)
    {
        var row = await db.WebhookConfigs.FindAsync([id], ct) ?? throw new NotFoundException("webhook not found");
        await HookScope(row.ProjectId, ct);
        if (enabled is null && body is null) return UnprocessableEntity(new { detail = "supply enabled or an update" });
        if (body is not null && ChangeHook(row, body) is string error) return UnprocessableEntity(new { detail = error });
        if (enabled.HasValue) row.Enabled = enabled.Value;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(Hook(row));
    }
    [HttpDelete("webhooks/{id:int}")]
    public async Task<IActionResult> DeleteHook(int id, CancellationToken ct)
    {
        var row = await db.WebhookConfigs.FindAsync([id], ct) ?? throw new NotFoundException("webhook not found");
        await HookScope(row.ProjectId, ct);
        db.Remove(row);
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }
    [HttpPost("notifications/{id:int}/read")]
    public async Task<IActionResult> Read(int id, CancellationToken ct)
    {
        var row = await db.Notifications.SingleOrDefaultAsync(n => n.Id == id && n.UserId == actor.UserId, ct)
            ?? throw new NotFoundException("notification not found");
        row.IsRead = true;
        await db.SaveChangesAsync(ct);
        return Ok(new { row.Id, row.UserId, row.Type, row.Title, row.Content, row.Link, row.IsRead, row.CreatedAt });
    }
    [HttpPost("notifications/read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        var count = await db.Notifications.Where(n => n.UserId == actor.UserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true), ct);
        return Ok(new { ok = true, count });
    }
    private void Admin()
    {
        if (!actor.IsAdmin) throw new ForbiddenException("administrator role required");
    }
    private async Task HookScope(int? project, CancellationToken ct)
    {
        if (project is int id) await access.RequireProjectOwnerAsync(id, ct);
        else Admin();
    }
    private static object Hook(WebhookConfig h) => new { h.Id, h.ProjectId, h.Name, h.Url, h.Enabled, events = JsonSerializer.Deserialize<string[]>(h.Events), h.CreatedAt };
    private static string? ChangeHook(WebhookConfig row, HookInput body)
    {
        var name = (body.Name ?? row.Name).Trim();
        if (name.Length is 0 or > 100) return "name must be 1-100 characters";
        var url = (body.Url ?? row.Url).Trim();
        if (url.Length > 2000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "HTTP(S) URL required";
        if (body.Secret?.Length > 256) return "secret must be at most 256 characters";
        if (body.Events.ValueKind != JsonValueKind.Undefined)
        {
            try
            {
                var events = body.Events.ValueKind == JsonValueKind.String
                    ? JsonSerializer.Deserialize<string[]>(body.Events.GetString()!) : body.Events.Deserialize<string[]>();
                if (events is null || events.Any(string.IsNullOrWhiteSpace)) return "events must be a string array";
                row.Events = JsonSerializer.Serialize(events.Distinct());
            }
            catch (JsonException) { return "events must be a string array"; }
        }
        row.Name = name; row.Url = url; row.UpdatedAt = DateTime.UtcNow;
        if (body.Secret != null) row.Secret = body.Secret;
        if (body.Enabled.HasValue) row.Enabled = body.Enabled.Value;
        return null;
    }
}
