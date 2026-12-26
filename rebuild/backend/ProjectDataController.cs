using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace AgentBoard.Rebuild;

public sealed class ProjectStatisticsCache(IConfiguration config) : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 512, TrackStatistics = true });
    private readonly object gate = new();
    private long version;
    private readonly int ttl = Math.Clamp(config.GetValue("Rebuild:StatisticsCacheSeconds", 60), 1, 3600);

    internal long Read(int id, out object? value)
    {
        lock (gate) { cache.TryGetValue(id, out value); return version; }
    }
    internal void Put(int id, long atVersion, object value)
    {
        lock (gate)
            if (atVersion == version) cache.Set(id, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(ttl) });
    }
    public void Invalidate()
    {
        lock (gate) { version++; cache.Clear(); }
    }
    internal object Statistics()
    {
        var s = cache.GetCurrentStatistics()!;
        var hits = s.TotalHits;
        var misses = s.TotalMisses;
        return new { size = s.CurrentEntryCount, hits, misses, hit_rate = hits + misses == 0 ? 0 : Math.Round((double)hits / (hits + misses), 4), default_ttl = ttl };
    }
    public void Dispose() => cache.Dispose();
}

[ApiController, Route("api")]
public sealed class ProjectDataController(AppDbContext db, IProjectAccessService access, ICurrentUser actor, ProjectStatisticsCache cache) : ControllerBase
{
    [HttpGet("cache/stats")]
    public IActionResult CacheStats() => Ok(cache.Statistics());

    [HttpGet("projects/{id:int}/stats")]
    public async Task<IActionResult> Stats(int id, CancellationToken ct)
    {
        await access.RequireProjectReadAsync(id, ct);
        var version = cache.Read(id, out var cached);
        if (cached != null) return Ok(cached);
        var rows = db.Tasks.Where(t => t.ProjectId == id);
        var counts = await rows.GroupBy(t => t.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(r => r.Key, r => r.Count, ct);
        var now = DateTime.UtcNow;
        var cutoff = now.AddDays(-30);
        var created = await rows.Where(t => t.CreatedAt >= cutoff).GroupBy(t => t.CreatedAt.Date)
            .OrderBy(g => g.Key).Select(g => new { Day = g.Key, Count = g.Count() }).ToListAsync(ct);
        var completed = await db.TaskStatusHistories
            .Where(h => h.ToStatus == "done" && h.FromStatus != "done" && h.CreatedAt >= cutoff &&
                        h.CreatedAt <= now && rows.Any(t => t.Id == h.TaskId))
            .GroupBy(h => h.CreatedAt.Date)
            .OrderBy(g => g.Key).Select(g => new { Day = g.Key, Count = g.Count() }).ToListAsync(ct);
        var total = counts.Values.Sum();
        var done = counts.GetValueOrDefault("done");
        var result = new
        {
            total_tasks = total,
            done_tasks = done,
            backlog_tasks = counts.GetValueOrDefault("todo"),
            active_tasks = counts.GetValueOrDefault("in_progress") + counts.GetValueOrDefault("in_review"),
            completion_rate = total == 0 ? 0 : Math.Round(done * 100d / total, 1),
            daily_created = created.Select(d => new { day = d.Day.ToString("yyyy-MM-dd"), d.Count }).ToArray(),
            daily_done = completed.Select(d => new { day = d.Day.ToString("yyyy-MM-dd"), d.Count }).ToArray()
        };
        cache.Put(id, version, result);
        return Ok(result);
    }

    [HttpGet("projects/{id:int}/export")]
    public async Task<IActionResult> Export(int id, CancellationToken ct, [RegularExpression("^json$")] string format = "json")
    {
        await access.RequireProjectReadAsync(id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var project = await db.Projects.Where(p => p.Id == id).Select(p => new
        {
            p.Id,
            p.Name,
            p.Key,
            p.Description,
            p.IsPrivate,
            p.IsArchived,
            p.ArchivedAt,
            p.ArchivedBy,
            p.CreatedAt
        }).SingleAsync(ct);
        var epicRows = db.Epics.Where(e => e.ProjectId == id);
        var epics = await epicRows.OrderBy(e => e.Id).Select(e => new { e.Id, e.ProjectId, e.Title, e.Status, e.Description, e.CreatedAt }).ToListAsync(ct);
        var storyRows = db.Stories.Where(s => epicRows.Any(e => e.Id == s.EpicId));
        var stories = await StoryProjection(storyRows).ToListAsync(ct);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.ProjectId == id || storyRows.Any(s => s.Id == t.StoryId))
            .OrderBy(t => t.Id).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { project, epics, stories, tasks = tasks.Select(BoardController.Wire) });
    }
    [HttpGet("stories/{id:int}/export")]
    public async Task<IActionResult> ExportStory(int id, CancellationToken ct, [RegularExpression("^json$")] string format = "json")
    {
        await access.RequireStoryReadAsync(id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var story = await StoryProjection(db.Stories.Where(s => s.Id == id)).SingleAsync(ct);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.StoryId == id).OrderBy(t => t.Id).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { story, tasks = tasks.Select(BoardController.Wire) });
    }
    private static IQueryable<object> StoryProjection(IQueryable<Story> rows) => rows.OrderBy(s => s.Id)
        .Select(s => (object)new
        {
            s.Id,
            s.EpicId,
            s.Title,
            s.Description,
            s.Status,
            s.NeedsDesign,
            s.InKanban,
            s.ReviewerId,
            s.ReviewRound,
            s.CreatedAt,
            owner_user_id = EF.Property<int?>(s, "OwnerUserId"),
            created_by_user_id = EF.Property<int?>(s, "CreatedByUserId")
        });

    [HttpPost("projects/{id:int}/import")]
    public async Task<IActionResult> Import(int id, JsonElement input, CancellationToken ct)
    {
        await access.RequireProjectWriteAsync(id, ct);
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("tasks", out var items) || items.ValueKind != JsonValueKind.Array)
            return UnprocessableEntity(new { detail = "tasks must be an array" });
        var imported = new List<object>(); var errors = new List<object>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var item in items.EnumerateArray())
        {
            string? title = null;
            try
            {
                if (item.ValueKind != JsonValueKind.Object) throw new ArgumentException("task must be an object");
                string? Field(string name) => item.TryGetProperty(name, out var v) ? v.GetString() : null;
                title = Field("title")?.Trim();
                var type = Field("type") ?? "dev"; var status = Field("status") ?? "todo"; var priority = Field("priority") ?? "medium";
                if (title?.Length is null or 0 or > 300) throw new ArgumentException("title must be 1-300 characters");
                if (type is not ("dev" or "bug" or "qa" or "design")) throw new ArgumentException("invalid task type");
                if (status is not ("todo" or "in_progress" or "in_review" or "done" or "blocked")) throw new ArgumentException("invalid status");
                if (priority is not ("highest" or "high" or "medium" or "low" or "lowest")) throw new ArgumentException("invalid priority");
                var row = new TaskItem
                {
                    ProjectId = id,
                    Title = title,
                    Type = type,
                    Status = status,
                    Priority = priority,
                    Description = Field("description") ?? "",
                    Spec = Field("spec") ?? "",
                    CreatedByUserId = actor.UserId,
                    OwnerUserId = actor.UserId,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                db.Add(row);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) { db.Entry(row).State = EntityState.Detached; errors.Add(new { title, error = "row violates a data constraint" }); continue; }
                imported.Add(new { row.Id, row.Title });
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { errors.Add(new { title = title ?? "?", error = error.Message }); }
        }
        await tx.CommitAsync(ct);
        return Ok(new { imported, errors });
    }
}
