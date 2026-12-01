using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

internal sealed class RunEventRecord
{
    public int Id { get; set; }
    public int RunId { get; set; }
    public string EventType { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public int? ActorUserId { get; set; }
    public int? ApiKeyId { get; set; }
    public int? AgentRegistryId { get; set; }
    public string? WorkerId { get; set; }
    public string? ActorUsernameSnapshot { get; set; }
    public string? ApiKeyPrefixSnapshot { get; set; }
    public string? AgentRefSnapshot { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[ApiController, Route("api")]
public sealed class RunEventsController(AppDbContext db,IProjectAccessService access,ICurrentUser actor) : ControllerBase
{
    private static readonly JsonSerializerOptions WireOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public sealed record EventInput([Required, StringLength(100)] string EventType, JsonObject Payload);
    public sealed record ProgressInput([StringLength(500)] string? Note);
    public sealed record RunInput(string? Status,string? Output,string? ErrorMessage,string? Summary,string? LogRef,DateTime? StartedAt,DateTime? FinishedAt,int? TaskId);

    [HttpGet("agent-runs/{id:int}/events")]
    public async Task<IActionResult> Events(int id, [FromQuery(Name="before_id"),Range(1,int.MaxValue)] int? before, CancellationToken ct, [Range(1,200)]int limit = 200)
    {
        await Read(id,ct);
        var rows = db.Set<RunEventRecord>().AsNoTracking().Where(e => e.RunId == id);
        rows = before.HasValue ? rows.Where(e => e.Id < before).OrderByDescending(e=>e.Id) : rows.OrderBy(e=>e.Id);
        return Ok((await rows.Take(limit).ToListAsync(ct)).Select(Wire));
    }

    [HttpPost("agent-runs/{id:int}/events")]
    public async Task<IActionResult> Event(int id, EventInput input, CancellationToken ct)
    {
        var r = await Write(id,"event",ct);
        var item = await AddEvent(r,input.EventType,input.Payload,ct);
        await db.SaveChangesAsync(ct);
        return StatusCode(201,Wire(item));
    }

    [HttpPost("agent-runs/{id:int}/progress")]
    public async Task<IActionResult> Progress(int id, ProgressInput input, CancellationToken ct)
    {
        var r = await Write(id,"progress",ct);
        if (r.Status != "running") throw new InvalidValueException("progress requires a running run");
        var now = DateTime.UtcNow;
        db.Entry(r).Property("LastProgressAt").CurrentValue = now;
        db.Entry(r).Property("LastProgressNote").CurrentValue = input.Note ?? "";
        db.Entry(r).Property("IsStale").CurrentValue = false;
        await db.SaveChangesAsync(ct);
        return Ok(new { r.Id,r.Status,last_progress_at = now,last_progress_note = input.Note ?? "",is_stale = false });
    }

    [HttpPatch("runs/{id:int}"), HttpPost("runs/{id:int}/report")]
    public async Task<IActionResult> Update(int id, RunInput input, CancellationToken ct)
    {
        var report = Request.Method == "POST";
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await Write(id, report ? "report" : "patch",ct);
        var next = input.Status;
        if (report && next is not ("success" or "failed" or "cancelled"))
            throw new InvalidValueException("report requires a terminal status");
        if (next is not (null or "pending" or "running" or "success" or "failed" or "cancelled"))
            throw new InvalidValueException("unknown run status");
        if (next != null && next != r.Status)
        {
            if (Terminal(r.Status) || next == "pending") throw new DuplicateException($"illegal run transition {r.Status} -> {next}");
            if (next == "running")
            {
                r.StartedAt ??= input.StartedAt ?? DateTime.UtcNow;
                db.Entry(r).Property("LastProgressAt").CurrentValue = r.StartedAt;
            }
            r.Status = next;
            if (Terminal(next)) r.FinishedAt ??= input.FinishedAt ?? DateTime.UtcNow;
            await AddEvent(r,"run." + next,new JsonObject { ["status"]=next },ct);
        }
        if (!report)
        {
            r.Output = input.Output ?? r.Output;
            r.ErrorMessage = input.ErrorMessage ?? r.ErrorMessage;
            r.StartedAt = input.StartedAt ?? r.StartedAt;
            r.FinishedAt = input.FinishedAt ?? r.FinishedAt;
            if (input.TaskId.HasValue && input.TaskId != r.TaskId)
            {
                var pid = await db.AgentSchedules.Where(s => s.Id == r.ScheduleId).Select(s=>s.ProjectId).SingleAsync(ct);
                if (!await db.Tasks.AnyAsync(t=>t.Id==input.TaskId && t.ProjectId==pid,ct)) throw new InvalidValueException("task must belong to the schedule project");
                r.TaskId = input.TaskId;
            }
        }
        r.Summary = report && r.Summary != null ? r.Summary : input.Summary ?? r.Summary;
        r.LogRef = report && r.LogRef != null ? r.LogRef : input.LogRef ?? r.LogRef;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(ScheduleController.RunWire(r));
    }

    [HttpDelete("runs/{id:int}")]
    public async Task<IActionResult> Delete(int id,CancellationToken ct)
    {
        db.AgentRuns.Remove(await Write(id,"delete",ct));
        await db.SaveChangesAsync(ct);
        return Ok(new { ok=true });
    }

    [HttpGet("agent-runs/{id:int}/events/stream"), Produces("text/event-stream")]
    public async Task Stream(int id, CancellationToken ct)
    {
        await Read(id,ct);
        int.TryParse(Request.Headers["Last-Event-ID"],out var cursor);
        cursor = Math.Max(0,cursor);
        Response.ContentType="text/event-stream";
        Response.Headers.CacheControl="no-cache";
        await Response.StartAsync(ct);
        var ping = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            var events = await db.Set<RunEventRecord>().AsNoTracking().Where(e => e.RunId==id && e.Id>cursor)
                .OrderBy(e=>e.Id).Take(200).ToListAsync(ct);
            foreach (var item in events)
            {
                cursor=item.Id;
                await Frame(cursor,item.EventType,Wire(item),ct);
                if (Terminal(item.EventType.Replace("run.","",StringComparison.Ordinal))) return;
            }
            if (events.Count==200) continue;
            var state = await db.AgentRuns.AsNoTracking().Where(r=>r.Id==id).Select(r=>new {r.Status,r.FinishedAt}).SingleOrDefaultAsync(ct);
            if (state is null) return;
            if (Terminal(state.Status))
            {
                // A terminal event and its state commit together. Drain any events committed
                // between the two database reads before synthesizing a final snapshot.
                if (await db.Set<RunEventRecord>().AnyAsync(e=>e.RunId==id && e.Id>cursor,ct)) continue;
                await Frame(cursor,"run."+state.Status,new { id=cursor,run_id=id,event_type="run."+state.Status,payload=new { state.Status },created_at=state.FinishedAt },ct);
                return;
            }
            if (DateTime.UtcNow - ping >= TimeSpan.FromSeconds(15))
            {
                await Response.WriteAsync(": ping\n\n",ct);
                await Response.Body.FlushAsync(ct);
                ping=DateTime.UtcNow;
            }
            await Task.Delay(800,ct);
        }
    }

    private async Task Frame(int id,string eventType,object wire,CancellationToken ct)
    {
        var safeType = eventType.Replace('\r',' ').Replace('\n',' ');
        await Response.WriteAsync($"id: {id}\nevent: {safeType}\ndata: {JsonSerializer.Serialize(wire,WireOptions)}\n\n",ct);
        await Response.Body.FlushAsync(ct);
    }
    private static bool Terminal(string status) => status is "success" or "failed" or "cancelled";
    private async Task<AgentRun> Find(int id,CancellationToken ct) => await db.AgentRuns.SingleOrDefaultAsync(r=>r.Id==id,ct) ?? throw new NotFoundException("run not found");
    private async Task Read(int id,CancellationToken ct)
    {
        var run = await Find(id,ct);
        var pid = await db.AgentSchedules.Where(s=>s.Id==run.ScheduleId).Select(s=>s.ProjectId).SingleAsync(ct);
        await access.RequireProjectReadAsync(pid,ct);
    }
    private async Task<AgentRun> Write(int id,string operation,CancellationToken ct)
    {
        var run=await Find(id,ct);
        if (actor.IsAdmin) return run;
        var pid=await db.AgentSchedules.Where(s=>s.Id==run.ScheduleId).Select(s=>s.ProjectId).SingleAsync(ct);
        var owner=await db.ProjectMembers.AnyAsync(m=>m.ProjectId==pid && m.UserId==actor.UserId && m.Role=="owner",ct);
        if (operation=="delete" && owner) return run;
        var lease=db.Entry(run).Property<string?>("LeaseWorkerId").CurrentValue;
        var expiry=db.Entry(run).Property<DateTime?>("LeaseExpiresAt").CurrentValue;
        if (!string.IsNullOrEmpty(lease) && expiry > DateTime.UtcNow && Request.Headers["X-Worker-ID"] != lease)
            throw new ForbiddenException("active lease worker required");
        if (owner && operation=="patch") return run;
        if(operation=="delete" || run.AgentRegistryId is null) throw new ForbiddenException("run mutation forbidden");
        var key=User.FindFirst("api_key_id")?.Value;
        var bound = int.TryParse(key,out var keyId)
            ? await db.ApiKeys.AnyAsync(k=>k.Id==keyId && k.Enabled && k.AgentRegistryId==run.AgentRegistryId,ct)
            : await db.Agents.AnyAsync(a=>a.Id==run.AgentRegistryId && a.UserId==actor.UserId,ct);
        return bound ? run : throw new ForbiddenException("bound agent required");
    }
    private async Task<RunEventRecord> AddEvent(AgentRun run,string type,JsonObject payload,CancellationToken ct)
    {
        var keyId=int.TryParse(User.FindFirst("api_key_id")?.Value,out var key) ? (int?)key : null;
        var bound = keyId.HasValue ? await (from k in db.ApiKeys join a in db.Agents on k.AgentRegistryId equals a.Id
            where k.Id==keyId select new {a.Id,a.AgentId}).SingleOrDefaultAsync(ct) : null;
        var item = new RunEventRecord {RunId=run.Id,EventType=type,Payload=payload.ToJsonString(),ActorUserId=actor.UserId,
            ApiKeyId=keyId,AgentRegistryId=bound?.Id,ActorUsernameSnapshot=actor.Username,ApiKeyPrefixSnapshot=User.FindFirst("api_key_prefix")?.Value,
            AgentRefSnapshot=bound?.AgentId};
        db.Add(item);
        return item;
    }
    private static object Wire(RunEventRecord e) => new {e.Id,e.RunId,e.EventType,payload=JsonNode.Parse(e.Payload),
        e.ActorUserId,e.ApiKeyId,e.AgentRegistryId,e.WorkerId,e.ActorUsernameSnapshot,e.ApiKeyPrefixSnapshot,e.AgentRefSnapshot,e.CreatedAt};
}
