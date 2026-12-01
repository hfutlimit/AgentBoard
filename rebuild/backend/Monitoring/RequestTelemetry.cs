using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using AgentBoard.Api.Middleware;
using AgentBoard.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace AgentBoard.Rebuild.Monitoring;

public sealed record RequestSample(DateTimeOffset Utc, string Method, string Route, int Status, double ElapsedMs, string RequestId);
public sealed record TelemetrySnapshot(long Requests, long Errors, double MeanMs, double P95Ms, long UptimeSeconds, RequestSample[] Recent)
{
    public AuditStatus? Audit { get; init; }
}

public sealed class RequestTelemetry(IMeterFactory factory)
{
    private readonly Meter meter = factory.Create("AgentBoard.Rebuild");
    private readonly Queue<RequestSample> samples = new();
    private readonly object gate = new();
    private readonly Stopwatch uptime = Stopwatch.StartNew();
    private long count, errors;
    private double elapsed;
    private Counter<long>? requests;
    private Histogram<double>? duration;
    private static readonly double[] BucketSeconds = [.005, .01, .025, .05, .1, .25, .5, 1, 2.5, 5, 10];
    private readonly Dictionary<(string Method, string Route, int Status), Series> series = new();
    private sealed class Series
    {
        public long Count;
        public double Seconds;
        public long[] Buckets { get; } = new long[BucketSeconds.Length];
    }

    public void Record(RequestSample sample)
    {
        lock (gate)
        {
            requests ??= meter.CreateCounter<long>("agentboard.http.requests");
            duration ??= meter.CreateHistogram<double>("agentboard.http.duration", "ms");
            count++;
            if (sample.Status >= 500) errors++;
            elapsed += sample.ElapsedMs;
            var key = (sample.Method, sample.Route, sample.Status);
            if (!series.TryGetValue(key, out var current)) series.Add(key, current = new());
            current.Count++;
            var seconds = sample.ElapsedMs / 1000d;
            current.Seconds += seconds;
            for (var i = 0; i < BucketSeconds.Length; i++)
                if (seconds <= BucketSeconds[i]) current.Buckets[i]++;
            if (samples.Count == 256) samples.Dequeue();
            samples.Enqueue(sample);
        }
        var tags = new TagList { { "http.request.method", sample.Method }, { "http.route", sample.Route }, { "http.response.status_code", sample.Status } };
        requests.Add(1, tags);
        duration.Record(sample.ElapsedMs, tags);
    }

    public string OpenMetrics(AuditStatus audit)
    {
        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        // Formatting can be slower than recording a request. Only hold the lock
        // while taking a consistent copy of each counter and its histogram.
        (string Method, string Route, int Status, long Count, double Seconds, long[] Buckets)[] snapshot;
        lock (gate)
            snapshot = series.Select(pair => (pair.Key.Method, pair.Key.Route, pair.Key.Status, pair.Value.Count,
                pair.Value.Seconds, (long[])pair.Value.Buckets.Clone())).ToArray();
        var output = new StringBuilder();
        output.Append("# HELP agentboard_http_requests Completed HTTP requests.\n# TYPE agentboard_http_requests counter\n");
        foreach (var value in snapshot)
            output.Append($"agentboard_http_requests_total{{method=\"{value.Method}\",route=\"{Escape(value.Route)}\",status=\"{value.Status}\"}} {value.Count}\n");
        output.Append("# HELP agentboard_http_request_duration_seconds HTTP request duration.\n# TYPE agentboard_http_request_duration_seconds histogram\n");
        foreach (var value in snapshot)
        {
            var labels = $"method=\"{value.Method}\",route=\"{Escape(value.Route)}\",status=\"{value.Status}\"";
            for (var i = 0; i < BucketSeconds.Length; i++)
                output.Append($"agentboard_http_request_duration_seconds_bucket{{{labels},le=\"{Number(BucketSeconds[i])}\"}} {value.Buckets[i]}\n");
            output.Append($"agentboard_http_request_duration_seconds_bucket{{{labels},le=\"+Inf\"}} {value.Count}\n");
            output.Append($"agentboard_http_request_duration_seconds_sum{{{labels}}} {Number(value.Seconds)}\n");
            output.Append($"agentboard_http_request_duration_seconds_count{{{labels}}} {value.Count}\n");
        }
        output.Append("# TYPE agentboard_audit_queued gauge\n").Append($"agentboard_audit_queued {audit.Queued}\n");
        output.Append("# TYPE agentboard_audit_persisted counter\n").Append($"agentboard_audit_persisted_total {audit.Persisted}\n");
        output.Append("# TYPE agentboard_audit_retries counter\n").Append($"agentboard_audit_retries_total {audit.RetryCount}\n");
        return output.Append("# EOF\n").ToString();
    }

    public TelemetrySnapshot Snapshot()
    {
        lock (gate)
        {
            var durations = samples.Select(s => s.ElapsedMs).Order().ToArray();
            var percentile = durations.Length == 0 ? 0 : durations[(int)Math.Ceiling(durations.Length * 0.95) - 1];
            return new(count, errors, count == 0 ? 0 : Math.Round(elapsed / count, 2), percentile,
                (long)uptime.Elapsed.TotalSeconds, samples.Reverse().Take(50).ToArray());
        }
    }
}

internal sealed class TelemetryMiddleware(RequestDelegate next, ILogger<TelemetryMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, RequestTelemetry telemetry, RequestAudit audit)
    {
        var started = Stopwatch.GetTimestamp();
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
        var method = context.Request.Method switch
        {
            "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS" => context.Request.Method,
            _ => "OTHER"
        };
        var status = 500;
        try
        {
            await next(context);
            status = context.Response.StatusCode;
        }
        finally
        {
            var duration = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2);
            var requestId = context.Items[RequestIdMiddleware.ContextKey]?.ToString() ?? context.TraceIdentifier;
            telemetry.Record(new(DateTimeOffset.UtcNow, method, route, status, duration, requestId));
            await audit.RecordAsync(context, status, duration);
            logger.LogInformation("HTTP {Method} {Route} returned {Status} in {ElapsedMs} ms ({RequestId})",
                method, route, status, duration, requestId);
        }
    }
}

[ApiController, Route("api/admin/telemetry")]
public sealed class TelemetryController(RequestTelemetry telemetry, RequestAudit audit, ICurrentUser actor) : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => !actor.IsAdmin ? StatusCode(actor.UserId is null ? 401 : 403, new { detail = "admin access required" }) : Ok(telemetry.Snapshot() with { Audit = audit.Snapshot() });

    [HttpGet("metrics")]
    public IActionResult Metrics() => !actor.IsAdmin
        ? StatusCode(actor.UserId is null ? 401 : 403, new { detail = "admin access required" })
        : Content(telemetry.OpenMetrics(audit.Snapshot()), "application/openmetrics-text; version=1.0.0; charset=utf-8");
}
