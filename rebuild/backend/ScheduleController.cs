using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Assignments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api")]
public sealed partial class ScheduleController(AppDbContext db, IProjectAccessService access, ICurrentUser actor) : ControllerBase
{
    public sealed record StartRun(int? TaskId, [StringLength(128)] string? IdempotencyKey);

    [HttpPost("schedules/{id:int}/runs")]
    public async Task<IActionResult> CreateRun(int id, StartRun body, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var schedule = await Get(id, true, ct);
        if (body.IdempotencyKey is not null && await db.AgentRuns.AnyAsync(r => r.IdempotencyKey == body.IdempotencyKey, ct))
            throw new DuplicateException("idempotency_key already exists");
        var agentId = schedule.Agent ?? Environment.GetEnvironmentVariable("AGENTBOARD_DEFAULT_AGENT") ?? "codex";
        var agent = await db.Agents.SingleOrDefaultAsync(a => a.AgentId == agentId, ct) ?? throw new NotFoundException("agent is not registered");
        if (!agent.Enabled) throw new InvalidValueException("agent is disabled");
        int? assignment = null;
        if (body.TaskId is int taskId)
        {
            var task = await db.Tasks.SingleOrDefaultAsync(t => t.Id == taskId && t.ProjectId == schedule.ProjectId, ct)
                ?? throw new NotFoundException("task does not belong to schedule project");
            var uid = agent.UserId ?? throw new ForbiddenException("agent must belong to the task owner");
            assignment = (await TaskAssignmentService.AssignAsync(db, task, uid, agent, "schedule", agent.AgentId, ct)).Id;
        }
        var run = new AgentRun { ScheduleId = id, TaskId = body.TaskId, AgentRegistryId = agent.Id, AssignmentId = assignment,
            Agent = agent.AgentId, Model = agent.Model, IdempotencyKey = body.IdempotencyKey, CreatedAt = DateTime.UtcNow };
        db.AgentRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return StatusCode(201, RunWire(run));
    }
    [HttpGet("projects/{project:int}/schedules")]
    public async Task<IActionResult> Schedules(int project, CancellationToken ct, [Range(1,200)] int limit = 100, [Range(0,int.MaxValue)] int offset = 0)
    {
        await access.RequireProjectReadAsync(project, ct);
        return Ok((await db.AgentSchedules.AsNoTracking().Where(s => s.ProjectId == project)
            .OrderByDescending(s => s.Id).Skip(offset).Take(limit).ToListAsync(ct)).Select(ScheduleWire));
    }

    [HttpGet("schedules/{id:int}")]
    public async Task<IActionResult> GetSchedule(int id, CancellationToken ct) => Ok(ScheduleWire(await Get(id, false, ct)));

    [HttpPost("projects/{project:int}/schedules")]
    public async Task<IActionResult> CreateSchedule(int project, JsonObject body, CancellationToken ct)
    {
        await access.RequireProjectWriteAsync(project, ct);
        var row = new AgentSchedule { ProjectId = project, CreatedBy = actor.UserId, CreatedAt = DateTime.UtcNow };
        await Set(row, body, ct);
        db.AgentSchedules.Add(row);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, ScheduleWire(row));
    }

    [HttpPatch("schedules/{id:int}")]
    public async Task<IActionResult> UpdateSchedule(int id, JsonObject body, CancellationToken ct)
    {
        var row = await Get(id, true, ct);
        await Set(row, body, ct);
        await db.SaveChangesAsync(ct);
        return Ok(ScheduleWire(row));
    }

    [HttpDelete("schedules/{id:int}")]
    public async Task<IActionResult> DeleteSchedule(int id, CancellationToken ct)
    {
        var row = await Get(id, true, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.AgentRuns.Where(r => r.ScheduleId == id).ExecuteDeleteAsync(ct);
        db.AgentSchedules.Remove(row);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }

    [HttpGet("schedules/{id:int}/runs")]
    public async Task<IActionResult> RunsForSchedule(int id, CancellationToken ct, [Range(1,200)]int limit = 100, [Range(0,int.MaxValue)]int offset = 0)
    {
        await Get(id, false, ct);
        return Ok((await db.AgentRuns.AsNoTracking().Where(r => r.ScheduleId == id)
            .OrderByDescending(r => r.Id).Skip(offset).Take(limit).ToListAsync(ct)).Select(RunWire));
    }

    [HttpGet("runs/{id:int}")]
    public async Task<IActionResult> Run(int id, CancellationToken ct)
    {
        var row = await db.AgentRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("run not found");
        await Get(row.ScheduleId, false, ct);
        return Ok(RunWire(row));
    }

    [HttpGet("runs"), HttpGet("tasks/{task:int}/runs")]
    public async Task<IActionResult> Records(int? task, string? status, string? q, string? agent, CancellationToken ct,
        [Range(1,200)]int limit = 100, [Range(0,int.MaxValue)]int offset = 0)
    {
        if (task.HasValue) await access.RequireTaskReadAsync(task.Value, ct);
        if (status is not (null or "pending" or "running" or "success" or "failed" or "cancelled"))
            throw new InvalidValueException("invalid run status");
        var query = from r in db.AgentRuns.AsNoTracking()
                    join s in db.AgentSchedules on r.ScheduleId equals s.Id
                    join p in db.Projects on s.ProjectId equals p.Id
                    join t in db.Tasks on r.TaskId equals t.Id into taskRows from t in taskRows.DefaultIfEmpty()
                    join a in db.Agents on r.AgentRegistryId equals a.Id into agents from a in agents.DefaultIfEmpty()
                    where (actor.IsAdmin || db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == actor.UserId))
                    && (task == null || r.TaskId == task) && (status == null || r.Status == status)
                    && (agent == null || r.Agent == agent || s.Agent == agent)
                    && (q == null || s.Title.Contains(q) || p.Name.Contains(q) || (t != null && t.Title.Contains(q)) ||
                        (r.Summary ?? "").Contains(q) || (r.Output ?? "").Contains(q) || (r.ErrorMessage ?? "").Contains(q))
                    orderby r.Id descending
                    select new {r.Id, r.ScheduleId, r.TaskId, r.Status, r.AgentRegistryId, r.AssignmentId, r.IdempotencyKey, r.Summary,
                        r.ErrorMessage, r.LogRef, r.StartedAt, r.FinishedAt, r.CreatedAt, project_id = p.Id, project_name = p.Name, project_key = p.Key,
                        schedule_title = s.Title, agent = r.Agent ?? s.Agent, agent_name = a == null ? null : a.Name, model = r.Model ?? (a == null ? "" : a.Model),
                        task_title = t == null ? s.Title : t.Title, task_description = t == null ? "" : (t.Description == "" ? t.Spec : t.Description),
                        has_output = r.Output != null && r.Output != "", output_preview = (r.Output ?? "").Substring(0,1000)};
        var total = await query.CountAsync(ct);
        return Ok(new { items = await query.Skip(offset).Take(limit).ToListAsync(ct), total });
    }

    private async Task<AgentSchedule> Get(int id, bool write, CancellationToken ct)
    {
        var row = await db.AgentSchedules.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("schedule not found");
        if (write) await access.RequireProjectOwnerAsync(row.ProjectId, ct);
        else await access.RequireProjectReadAsync(row.ProjectId, ct);
        return row;
    }

    private async Task Set(AgentSchedule s, JsonObject body, CancellationToken ct)
    {
        try
        {
            s.Title = (body["title"]?.GetValue<string>() ?? s.Title).Trim();
            s.ScheduleType = body["schedule_type"]?.GetValue<string>() ?? s.ScheduleType;
            s.CronExpr = s.ScheduleType == "once" ? null : body["cron_expr"]?.GetValue<string>() ?? s.CronExpr;
            if (body.ContainsKey("agent")) s.Agent = (string?)body["agent"];
            if (body.ContainsKey("task_id")) s.TaskId = (int?)body["task_id"];
            if (body.ContainsKey("epic_id")) s.EpicId = (int?)body["epic_id"];
            if (body.ContainsKey("task_priority")) s.TaskPriority = (string?)body["task_priority"];
            if (body.ContainsKey("task_type")) s.TaskType = (string?)body["task_type"];
            if (body["enabled"] is not null) s.Enabled = body["enabled"]!.GetValue<bool>();
            if (body["next_run_at"] is not null) s.NextRunAt = body["next_run_at"]!.GetValue<DateTime>();
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        { throw new InvalidValueException("invalid schedule field"); }
        if (s.Title.Length is 0 or > 300 || s.ScheduleType is not ("cron" or "once"))
            throw new InvalidValueException("invalid schedule title or type");
        if (s.ScheduleType == "cron" && !ValidCron(s.CronExpr)) throw new InvalidValueException("invalid cron expression");
        if (s.TaskPriority is not (null or "highest" or "high" or "medium" or "low" or "lowest") ||
            s.TaskType is not (null or "bug" or "dev" or "qa" or "design"))
            throw new InvalidValueException("invalid schedule filters");
        if (s.TaskId.HasValue && !await db.Tasks.AnyAsync(t => t.Id == s.TaskId && t.ProjectId == s.ProjectId, ct))
            throw new InvalidValueException("task must belong to this project");
        if (s.EpicId.HasValue && !await db.Epics.AnyAsync(e => e.Id == s.EpicId && e.ProjectId == s.ProjectId, ct))
            throw new InvalidValueException("epic must belong to this project");
        s.UpdatedAt = DateTime.UtcNow;
    }
    private static bool ValidCron(string? cron)
    {
        var fields = (cron ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return false;
        int[] low = [0,0,1,1,0], high = [59,23,31,12,7];
        for (var i = 0; i < fields.Length; i++)
            foreach (var part in fields[i].Split(','))
            {
                var step = part.Split('/');
                if (step.Length > 2 || (step.Length == 2 && (!int.TryParse(step[1], out var n) || n <= 0))) return false;
                if (step[0] == "*") continue;
                var bounds = step[0].Split('-');
                if (bounds.Length > 2 || !int.TryParse(bounds[0],out var from) || !int.TryParse(bounds[^1],out var to) || from < low[i] || to < from || to > high[i]) return false;
            }
        return true;
    }
    private static object ScheduleWire(AgentSchedule s) => new {s.Id,s.ProjectId,s.Title,s.ScheduleType,s.CronExpr,s.Agent,s.TaskId,s.TaskPriority,
        s.TaskType,s.EpicId,s.Enabled,s.NextRunAt,s.LastRunAt,s.CreatedAt,s.UpdatedAt};
    internal static object RunWire(AgentRun r) => new {r.Id,r.ScheduleId,r.TaskId,r.AgentRegistryId,r.AssignmentId,r.Agent,r.Model,r.Status,
        r.IdempotencyKey,r.StartedAt,r.FinishedAt,r.Output,r.ErrorMessage,r.Summary,r.LogRef,r.CreatedAt};
}
