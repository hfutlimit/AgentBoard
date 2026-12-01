using AgentBoard.Application.Abstractions;
using AgentBoard.Application.Board;
using AgentBoard.Rebuild.Monitoring;
using Microsoft.AspNetCore.Mvc;

namespace AgentBoard.Rebuild.Assistant;

public sealed record AssistantQuestion(string? Question);

[ApiController, Route("api/admin/assistant")]
public sealed class AssistantController(
    ICurrentUser actor, RequestTelemetry telemetry, IBoardProvider board,
    IHttpClientFactory clients, IConfiguration configuration, ILogger<AssistantController> log) : ControllerBase
{
    private readonly WorkBuddyClient model = new(clients, configuration);

    [HttpGet]
    public IActionResult Status() => actor.IsAdmin
        ? Ok(new { configured = model.IsConfigured, model = model.Model })
        : Denied();

    [HttpPost, RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Ask(AssistantQuestion body, CancellationToken ct)
    {
        if (!actor.IsAdmin) return Denied();
        var question = body.Question?.Trim();
        if (string.IsNullOrEmpty(question) || question.Length > 2000)
            return UnprocessableEntity(new { detail = "请输入 1 至 2000 字的问题。" });

        var metrics = telemetry.Snapshot();
        var overview = await board.GetOverviewAsync(actor.UserId, true, ct);
        var snapshot = new {
            measured_at = DateTimeOffset.UtcNow, uptime_seconds = metrics.UptimeSeconds,
            requests = metrics.Requests, server_errors = metrics.Errors,
            mean_ms = metrics.MeanMs, p95_ms = metrics.P95Ms,
            projects = overview.Counts.Projects, stories = overview.Counts.Stories,
            tasks = overview.Counts.Tasks, done_tasks = overview.Counts.DoneTasks
        };
        try
        {
            var reply = await model.AskAsync(question, snapshot, ct);
            log.LogInformation("Admin assistant completed with model {Model}", reply.Model);
            return Ok(new { reply.Answer, reply.Model, snapshot });
        }
        catch (WorkBuddyFailure e)
        {
            log.LogWarning("Admin assistant model request failed with status {Status}", e.Status);
            return StatusCode(e.Status, new { detail = e.Message });
        }
    }

    private ObjectResult Denied() => StatusCode(actor.UserId.HasValue ? 403 : 401, new { detail = "需要管理员权限。" });
}
