using System.Text.Json.Nodes;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Behavior;

public sealed record PreviewInput(string WorkType = "implementation", int? AgentId = null,
    JsonObject? Payload = null, string? ProjectInstructions = null);

[ApiController, Route("api")]
public sealed class BehaviorController(AppDbContext db, IProjectAccessService access, ICurrentUser actor) : ControllerBase
{
    private const string ProjectPath = "projects/{projectId:int}/behavior";
    private const string AgentPath = "projects/{projectId:int}/agents/{agentId:int}/behavior";

    [HttpGet(ProjectPath), HttpGet(AgentPath)]
    public Task<IActionResult> Read(int projectId, int? agentId, [FromQuery(Name="work_type")] string? type, CancellationToken ct) =>
        ReadEffective(projectId, agentId, type ?? "implementation", ct);

    [HttpGet("agent-behavior/effective")]
    public async Task<IActionResult> Effective([FromQuery(Name="project_id")] int? projectId, [FromQuery(Name="agent_id")] int? agentId,
        [FromQuery(Name="work_type")] string? type, CancellationToken ct)
    {
        if (actor.UserId is null) return Unauthorized();
        if (type is not null && !BehaviorPolicy.IsKnown(type)) return BadRequest(new { detail = "unknown work_type" });
        return await ReadEffective(projectId, agentId, type, ct);
    }

    private async Task<IActionResult> ReadEffective(int? projectId, int? agentId, string? type, CancellationToken ct)
    {
        if (projectId.HasValue) await access.RequireProjectReadAsync(projectId.Value, ct);
        return Ok(await Resolve(projectId, agentId, type, null, ct));
    }

    private async Task<JsonObject> Resolve(int? project, int? agent, string? type, JsonObject? preview, CancellationToken ct)
    {
        var rows = await db.Set<BehaviorOverride>().AsNoTracking()
            .Where(r => (r.ProjectId == project || r.ProjectId == null) && (r.AgentId == agent || r.AgentId == null) &&
                        (r.WorkType == null || r.WorkType == type)).OrderBy(r => r.Id).ToListAsync(ct);
        var effective = BehaviorPolicy.Defaults(type);
        bool Apply(int? p, int? a, string? t, string source, JsonObject? draft = null)
        {
            var row = rows.FirstOrDefault(r => r.ProjectId == p && r.AgentId == a && r.WorkType == t);
            var layer = draft ?? (row is null ? null : JsonNode.Parse(row.ConfigJson)!.AsObject());
            if (layer is null) return false;
            BehaviorPolicy.Merge(effective, layer);
            effective["sources"]![source] = true;
            return true;
        }
        if (project.HasValue) Apply(project, null, null, "project");
        if (project.HasValue && agent.HasValue) Apply(project, agent, null, "project_agent");
        if (preview is not null || project.HasValue && agent.HasValue && type is not null)
        {
            if (Apply(project, agent, type, "project_agent_work_type", preview)) return effective;
        }
        if (agent.HasValue && type is not null) Apply(null, agent, type, "legacy_agent_work_type");
        return effective;
    }

    [HttpPut(ProjectPath), HttpPut(AgentPath)]
    public async Task<IActionResult> Update(int projectId, int? agentId, [FromQuery(Name="work_type")] string? type,
        [FromBody] JsonObject body, CancellationToken ct)
    {
        await access.RequireProjectOwnerAsync(projectId, ct);
        if (BehaviorPolicy.Validate(body) is { } error) return UnprocessableEntity(new { detail = error });
        if (agentId.HasValue && !await db.Agents.AnyAsync(a => a.Id == agentId, ct)) return NotFound(new {detail="Agent not found"});
        type = string.IsNullOrWhiteSpace(type) ? null : type.Trim().ToLowerInvariant();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var set = db.Set<BehaviorOverride>();
        var row = await set.FirstOrDefaultAsync(x => x.ProjectId == projectId && x.AgentId == agentId && x.WorkType == type, ct);
        if (row is null) { row = new() { ProjectId = projectId, AgentId = agentId, WorkType = type }; set.Add(row); }
        row.ConfigJson = body.ToJsonString();
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { status = "ok", row.Id, row.ProjectId, row.AgentId, row.WorkType });
    }

    [HttpDelete(ProjectPath), HttpDelete(AgentPath)]
    public async Task<IActionResult> Reset(int projectId, int? agentId, [FromQuery(Name="work_type")] string? type, CancellationToken ct)
    {
        await access.RequireProjectOwnerAsync(projectId, ct);
        int count = await db.Set<BehaviorOverride>().Where(x => x.ProjectId == projectId && x.AgentId == agentId && x.WorkType == type)
            .ExecuteDeleteAsync(ct);
        return Ok(new { status = "ok", deleted = count > 0 });
    }

    [HttpPost("projects/{projectId:int}/agents/behavior/preview")]
    public async Task<IActionResult> Preview(int projectId, PreviewInput body, CancellationToken ct)
    {
        await access.RequireProjectReadAsync(projectId, ct);
        if (body.Payload is not null && BehaviorPolicy.Validate(body.Payload) is { } error) return UnprocessableEntity(new {detail=error});
        var config = await Resolve(projectId, body.AgentId, body.WorkType, body.Payload, ct);
        return Ok(new { body.WorkType, effective_config = config, rendered_prompt = BehaviorPolicy.Preview(body.WorkType, config, body.ProjectInstructions) });
    }
}
