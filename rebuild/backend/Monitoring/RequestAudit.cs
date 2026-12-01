using System.ComponentModel.DataAnnotations;
using System.Threading.Channels;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Monitoring;

public sealed record AuditStatus(int Queued, long Persisted, long RetryCount);

public sealed class RequestAudit(IServiceScopeFactory scopes, ILogger<RequestAudit> log) : BackgroundService
{
    private readonly Channel<AuditLog> queue = Channel.CreateBounded<AuditLog>(new BoundedChannelOptions(2048) { SingleReader = true });
    private long persisted;
    private long retries;

    public AuditStatus Snapshot() => new(queue.Reader.Count, Interlocked.Read(ref persisted), Interlocked.Read(ref retries));

    private static readonly Dictionary<string, string> EntityTypes = new()
    {
        ["projects"] = "project",
        ["epics"] = "epic",
        ["stories"] = "story",
        ["tasks"] = "task",
        ["documents"] = "document",
        ["sprints"] = "sprint",
        ["schedules"] = "schedule",
        ["agent-runs"] = "run",
        ["runs"] = "run",
        ["proposals"] = "proposal",
        ["attachments"] = "attachment",
        ["dependencies"] = "dependency",
        ["comments"] = "comment",
        ["api-keys"] = "api_key"
    };

    public ValueTask RecordAsync(HttpContext ctx, int status, double duration)
    {
        var path = ctx.Request.Path.Value ?? "";
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) || path is "/api/meta" or "/api/health" or "/api/audit-logs" || ctx.Request.Path.StartsWithSegments("/api/admin/telemetry"))
            return ValueTask.CompletedTask;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var kind = parts.Length >= 2 ? EntityTypes.GetValueOrDefault(parts[1], "") : "";
        var row = new AuditLog
        {
            UserId = int.TryParse(ctx.User.FindFirst("uid")?.Value, out var uid) ? uid : null,
            EntityType = kind,
            EntityId = kind.Length > 0 && parts.Length >= 3 && int.TryParse(parts[2], out var id) ? id : null,
            Method = ctx.Request.Method,
            Action = ctx.Request.Method,
            Path = path[..Math.Min(path.Length, 1000)],
            ResponseStatus = status,
            DurationMs = (int)Math.Min(duration, int.MaxValue),
            CreatedAt = DateTime.UtcNow
        };
        return queue.Writer.WriteAsync(row);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var batch = new List<AuditLog>(64);
        while (await queue.Reader.WaitToReadAsync(ct))
        {
            batch.Clear();
            while (batch.Count < 64 && queue.Reader.TryRead(out var item)) batch.Add(item);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    db.AuditLogs.AddRange(batch);
                    await db.SaveChangesAsync(ct);
                    Interlocked.Add(ref persisted, batch.Count);
                    break;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref retries);
                    log.LogError(error, "Failed to persist {Count} audit records, retrying", batch.Count);
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                }
            }
        }
    }
    public override async Task StopAsync(CancellationToken ct)
    {
        queue.Writer.TryComplete();
        try
        {
            if (ExecuteTask is not null) await ExecuteTask.WaitAsync(ct);
        }
        finally
        {
            await base.StopAsync(ct);
        }
    }
}

[ApiController, Route("api/audit-logs")]
public sealed class AuditTrailController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery(Name = "entity_type")] string? entityType, [FromQuery(Name = "entity_id")] int? entityId,
        [FromQuery(Name = "user_id")] int? userId, string? action, [FromQuery(Name = "project_id")] int? projectId, CancellationToken ct,
        [Range(1, 200)] int limit = 50, [Range(0, int.MaxValue)] int offset = 0)
    {
        if (!actor.IsAdmin) return StatusCode(403, new { detail = "admin access required" });
        var rows = db.AuditLogs.AsNoTracking().Where(a => (entityType == null || a.EntityType == entityType)
            && (entityId == null || a.EntityId == entityId) && (userId == null || a.UserId == userId) && (action == null || a.Action == action));
        if (projectId is int pid)
        {
            var prefix = $"/api/projects/{pid}";
            rows = rows.Where(a => a.Path == prefix || a.Path.StartsWith(prefix + "/"));
        }
        var total = await rows.CountAsync(ct);
        return Ok(new
        {
            items = await rows.OrderByDescending(a => a.Id).Skip(offset).Take(limit).Select(a => new
            {
                a.Id,
                a.UserId,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.Method,
                a.Path,
                a.ResponseStatus,
                a.DurationMs,
                a.CreatedAt
            }).ToListAsync(ct),
            total
        });
    }
}
