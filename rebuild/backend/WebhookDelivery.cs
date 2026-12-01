using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Assignments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

internal sealed class WebhookDelivery
{
    public int Id { get; set; }
    public int HookId { get; set; }
    public string Event { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DateTime DueAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public int Attempts { get; set; }
    public int? LastStatus { get; set; }
}

// The legacy sender is best effort. Persist the matched destinations after a
// successful action; a receiver's network latency never holds a business request.
internal sealed class WebhookEventFilter(AppDbContext db, ICurrentUser actor, ILogger<WebhookEventFilter> log) : IAsyncActionFilter
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var result = await next();
        if (result.Exception != null || result.Result is not ObjectResult { Value: not null } response || response.StatusCode is >= 300) return;
        var action = (ControllerActionDescriptor)context.ActionDescriptor;
        var name = (action.ControllerName, action.ActionName);
        if (name is not (("Board", "CreateStory") or ("Stories", "Confirm" or "Complete") or ("Comments", "CreateStoryComment")
            or ("Assignment", "Submit" or "Review" or "AssignReviewer" or "HumanConfirmation"))) return;
        try
        {
            var ct = context.HttpContext.RequestAborted;
            var value = JsonSerializer.SerializeToElement(response.Value, Wire);
            var id = value.GetProperty("id").GetInt32();
            if (action.ControllerName == "Assignment")
            {
                var task = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id, ct);
                var events = db.ChangeTracker.Entries<AssignmentEvent>().Select(e => e.Entity)
                    .Where(e => e.EntityType == "task" && e.EntityId == id).ToArray();
                var reviews = events.Count(e => e.Event == "task.review_requested");
                foreach (var e in events)
                {
                    object? data = e.Event switch
                    {
                        "task.ready_for_review" => new { id, task.AssigneeId, task.Status },
                        "task.review_requested" => new { id, reviewer_id = e.RefId, task.Status, fan_out = reviews },
                        "task.reviewed" when action.ActionName == "HumanConfirmation" => new { id, by = actor.UserId, decision = "confirmed" },
                        "task.reviewed" or "task.rejected" or "task.review_vote_cast" => new { id, task.Status, task.ReviewerId, task.ReviewRound },
                        _ => null
                    };
                    if (data != null) await Stage(task.ProjectId, e.Event, data, ct);
                }
            }
            else
            {
                var comment = action.ActionName == "CreateStoryComment";
                var sid = comment ? (int)context.ActionArguments["sid"]! : id;
                var story = await (from s in db.Stories
                                   join e in db.Epics on s.EpicId equals e.Id
                                   where s.Id == sid
                                   select new { s.Id, s.EpicId, s.Title, s.Status, e.ProjectId }).SingleAsync(ct);
                var (eventName, data) = action.ActionName switch
                {
                    "CreateStory" => ("story.created", (object)new { story.Id, story.EpicId, story.Title, story.Status }),
                    "Confirm" => ("story.confirmed", new { story.Id, story.EpicId, story.Status }),
                    "Complete" => ("story.completed", new { story.Id, story.Status }),
                    _ => ("story.comment_replied", new { id = sid, comment_id = id, by = value.GetProperty("author").GetString() })
                };
                await Stage(story.ProjectId, eventName, data, ct);
            }
            if (db.ChangeTracker.Entries<WebhookDelivery>().Any(e => e.State == EntityState.Added)) await db.SaveChangesAsync(ct);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            log.LogWarning("Webhook event could not be queued for {Action} ({FailureType})", action.ActionName, failure.GetType().Name);
        }
    }
    private async Task Stage(int project, string eventName, object payload, CancellationToken ct)
    {
        var hooks = await db.WebhookConfigs.AsNoTracking().Where(h => h.Enabled && (h.ProjectId == null || h.ProjectId == project))
            .Select(h => new { h.Id, h.Events }).ToListAsync(ct);
        var json = JsonSerializer.Serialize(payload, Wire);
        foreach (var hook in hooks)
        {
            string[]? names;
            try { names = JsonSerializer.Deserialize<string[]>(hook.Events); } catch (JsonException) { continue; }
            if (names is { Length: 0 } || names?.Contains(eventName, StringComparer.Ordinal) == true)
                db.Add(new WebhookDelivery { HookId = hook.Id, Event = eventName, Payload = json });
        }
    }
}

internal sealed class WebhookSender(IServiceScopeFactory scopes, IHttpClientFactory clients, ILogger<WebhookSender> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var cleanup = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                if (now >= cleanup)
                {
                    await db.Set<WebhookDelivery>().Where(d => d.FinishedAt < now.AddDays(-7)).ExecuteDeleteAsync(stop);
                    cleanup = now.AddHours(1);
                }
                var ids = await db.Set<WebhookDelivery>().Where(d => d.FinishedAt == null && d.DueAt <= now)
                    .OrderBy(d => d.DueAt).ThenBy(d => d.Id).Select(d => d.Id).Take(10).ToListAsync(stop);
                foreach (var id in ids) await Deliver(db, id, stop);
                if (ids.Count != 0) continue;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception failure) { log.LogWarning("Webhook queue unavailable ({FailureType})", failure.GetType().Name); }
            await Task.Delay(1500, stop);
        }
    }
    private async Task Deliver(AppDbContext db, int id, CancellationToken stop)
    {
        var now = DateTime.UtcNow;
        var lease = now.AddMinutes(1);
        var eligible = db.Set<WebhookDelivery>().Where(d => d.Id == id && d.FinishedAt == null && d.DueAt <= now);
        if (await eligible.ExecuteUpdateAsync(s => s.SetProperty(d => d.DueAt, lease).SetProperty(d => d.Attempts, d => d.Attempts + 1), stop) != 1) return;
        var job = await db.Set<WebhookDelivery>().AsNoTracking().SingleAsync(d => d.Id == id, stop);
        var hook = await db.WebhookConfigs.AsNoTracking().FirstOrDefaultAsync(h => h.Id == job.HookId && h.Enabled, stop);
        int? status = null;
        if (hook != null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using var client = clients.CreateClient("ProjectIntegrations");
                using var message = new HttpRequestMessage(HttpMethod.Post, hook.Url);
                message.Headers.UserAgent.ParseAdd("AgentBoard-Webhook/1.0");
                message.Headers.TryAddWithoutValidation("X-AgentBoard-Delivery", job.Id.ToString());
                using var doc = JsonDocument.Parse(job.Payload);
                var data = doc.RootElement;
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                var payload = string.IsNullOrEmpty(hook.Secret) ? JsonSerializer.SerializeToUtf8Bytes(new { @event = job.Event, data })
                    : JsonSerializer.SerializeToUtf8Bytes(new { @event = job.Event, timestamp, data });
                if (!string.IsNullOrEmpty(hook.Secret))
                {
                    var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(hook.Secret), payload);
                    message.Headers.TryAddWithoutValidation("X-AgentBoard-Signature", Convert.ToHexStringLower(signature));
                    message.Headers.TryAddWithoutValidation("X-AgentBoard-Timestamp", timestamp);
                }
                message.Content = new ByteArrayContent(payload);
                message.Content.Headers.ContentType = new("application/json");
                using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                status = (int)response.StatusCode;
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            catch (HttpRequestException) { }
        }
        var success = status is >= 200 and < 300;
        var finished = hook == null || success || job.Attempts >= 5 ? DateTime.UtcNow : (DateTime?)null;
        if (!success && hook != null) log.LogWarning("Webhook {HookId} delivery {Id} attempt {Attempt} returned {Status}", hook.Id, id, job.Attempts, status);
        var again = DateTime.UtcNow.AddSeconds(Math.Pow(2, Math.Min(job.Attempts, 10)));
        await db.Set<WebhookDelivery>().Where(d => d.Id == id && d.DueAt == lease).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.FinishedAt, finished).SetProperty(d => d.LastStatus, status).SetProperty(d => d.DueAt, again), stop);
    }
}
