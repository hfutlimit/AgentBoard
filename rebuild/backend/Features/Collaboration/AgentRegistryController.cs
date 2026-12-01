using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Infrastructure.Scheduling;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api/agents")]
public sealed class AgentRegistryController(AppDbContext db, ICurrentUser actor, AgentPresenceFeed feed) : ControllerBase
{
    internal static object Public(Agent a) => new { a.Id, a.AgentId, a.Name, a.Roles, a.Capabilities, a.Model,
        a.Online, a.Enabled, a.LastHeartbeat, a.LastProbeAt, a.CreatedAt, a.UpdatedAt };
    private bool CanManage(Agent a) => actor.IsAdmin || actor.UserId != null && (a.UserId == null || a.UserId == actor.UserId);
    private static string[] Roles(string json) => JsonSerializer.Deserialize<string[]>(json) ?? [];

    [HttpGet]
    public async Task<IActionResult> List(bool? online, string? role, CancellationToken ct)
    {
        var rows = await db.Agents.AsNoTracking().Where(a => online == null || a.Online == online)
            .OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        return Ok(rows.Where(a => role == null || Roles(a.Roles).Contains(role)).Select(Public));
    }

    [HttpGet("{agentId}")]
    public async Task<IActionResult> Get(string agentId, CancellationToken ct) =>
        await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.AgentId == agentId, ct) is { } row ? Ok(Public(row)) : NotFound();

    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterAgent body, CancellationToken ct)
    {
        if (actor.UserId == null) return Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == body.AgentId.Trim(), ct);
        if (row == null)
        {
            row = new Agent { AgentId = body.AgentId.Trim(), CreatedAt = DateTime.UtcNow, UserId = actor.UserId };
            db.Agents.Add(row);
        }
        if (!CanManage(row)) return StatusCode(403);
        row.AuthKey = body.AuthKey ?? "";
        var problem = Apply(row, body.Name, body.Roles ?? "[]", body.Capabilities, body.Model ?? "", body.CliCommand ?? "", null);
        if (problem != null) return UnprocessableEntity(new { detail = problem });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        feed.Publish(new { type = "agent_state", agent = Public(row) });
        return StatusCode(201, Public(row));
    }

    [HttpPut("{agentId}")]
    public async Task<IActionResult> Update(string agentId, EditAgent body, CancellationToken ct)
    {
        var row = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
        if (row == null) return NotFound();
        if (!CanManage(row)) return StatusCode(403);
        if (body.UserId.HasValue && (!actor.IsAdmin || !await db.Users.AnyAsync(u => u.Id == body.UserId, ct))) return StatusCode(403);
        var problem = Apply(row, body.Name, body.Roles, body.Capabilities, body.Model, body.CliCommand, body.Enabled);
        if (problem != null) return UnprocessableEntity(new { detail = problem });
        if (body.UserId.HasValue) row.UserId = body.UserId;
        await db.SaveChangesAsync(ct);
        feed.Publish(new { type = "agent_state", agent = Public(row) });
        return Ok(Public(row));
    }

    private static string? Apply(Agent row, string? name, string? roles, JsonElement? capabilities,
        string? model, string? command, bool? enabled)
    {
        var cli = (command ?? row.CliCommand).Replace("{model}", model ?? row.Model).ToLowerInvariant();
        if (ForbiddenCommands.Any(cli.Contains) || cli.Any(c => ";|&><`$\r\n".Contains(c))) return "命令模板包含不支持的 shell 字符";
        if (roles != null)
        {
            try { row.Roles = JsonSerializer.Serialize(Roles(roles)); }
            catch (JsonException) { return "roles 必须是字符串数组"; }
        }
        if (capabilities.HasValue)
        {
            var value = capabilities.Value;
            var json = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            var profile = AgentCapabilityJson.ParseProfile(json);
            row.Capabilities = JsonSerializer.Serialize(profile.Select(p => new { name = p.Key, level = p.Value }));
        }
        if (name != null) row.Name = name.Trim();
        if (model != null) row.Model = model;
        if (command != null) row.CliCommand = command;
        if (enabled.HasValue) row.Enabled = enabled.Value;
        row.UpdatedAt = DateTime.UtcNow;
        return null;
    }
    private static readonly string[] ForbiddenCommands = ["cmd /c", "cmd.exe /c", "powershell", "pwsh",
        "bash -c", "sh -c", "zsh -c", "cmd /k", "cmd.exe /k", "/bin/sh", "/bin/bash", "wscript", "cscript", "nohup"];

    [HttpDelete("{agentId}")]
    public async Task<IActionResult> Delete(string agentId, CancellationToken ct)
    {
        var row = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
        if (row == null) return NotFound();
        if (!CanManage(row)) return StatusCode(403);
        db.Remove(row);
        await db.SaveChangesAsync(ct);
        feed.Publish(new { type = "agent_deleted", agent_id = agentId });
        return Ok(new { ok = true });
    }

    [HttpPost("{agentId}/heartbeat")]
    public Task<IActionResult> Heartbeat(string agentId, AgentHeartbeat? body, CancellationToken ct) =>
        Presence(agentId, body?.ProbeOk ?? true, body?.ProbeMessage, ct);
    [HttpPost("{agentId}/deregister")]
    public Task<IActionResult> Deregister(string agentId, AgentHeartbeat? body, CancellationToken ct) =>
        Presence(agentId, false, body?.ProbeMessage, ct);

    private async Task<IActionResult> Presence(string agentId, bool online, string? message, CancellationToken ct)
    {
        var row = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
        if (row == null) return NotFound();
        if (!CanManage(row)) return StatusCode(403);
        row.Online = online;
        row.LastHeartbeat = row.UpdatedAt = DateTime.UtcNow;
        if (message != null) { row.ProbeMessage = message; row.LastProbeAt = row.LastHeartbeat; }
        await db.SaveChangesAsync(ct);
        feed.Publish(new { type = "agent_state", agent = Public(row) });
        return Ok(Public(row));
    }
    [HttpPost("{agentId}/probe")]
    public async Task<IActionResult> Probe(string agentId, CancellationToken ct)
    {
        if (actor.UserId == null) return Unauthorized();
        var row = await db.Agents.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);
        if (row == null) return NotFound();
        if (!CanManage(row)) return StatusCode(403);
        row.LastProbeAt = row.UpdatedAt = DateTime.UtcNow;
        row.ProbeMessage = string.IsNullOrWhiteSpace(row.CliCommand) ? "未配置 CLI 命令" : "命令模板已配置，在线状态由 Worker 心跳更新";
        await db.SaveChangesAsync(ct);
        feed.Publish(new { type = "agent_state", agent = Public(row) });
        return Ok(new { row.ProbeMessage, row.LastProbeAt });
    }
}

public sealed record RegisterAgent([Required,MaxLength(64)] string AgentId, [Required,MaxLength(100)] string Name,
    string? Roles, JsonElement? Capabilities, [MaxLength(100)] string? Model, [MaxLength(500)] string? CliCommand, [MaxLength(100)] string? AuthKey);
public sealed record EditAgent([MinLength(1),MaxLength(100)] string? Name, string? Roles, JsonElement? Capabilities,
    [MaxLength(100)] string? Model, [MaxLength(500)] string? CliCommand, bool? Enabled, int? UserId);
public sealed record AgentHeartbeat(bool? ProbeOk, [MaxLength(300)] string? ProbeMessage);
