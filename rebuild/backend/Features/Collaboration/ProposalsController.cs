using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api/proposals")]
public sealed class ProposalsController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);

    [HttpGet]
    public async Task<IActionResult> List(int? project_id, string? status, string? q,
        [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0, CancellationToken ct = default)
    {
        var rows = scope.Proposals();
        if (project_id.HasValue) rows = rows.Where(p => p.ProjectId == project_id);
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!ProposalWorkflow.Known(status)) return UnprocessableEntity();
            rows = rows.Where(p => p.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(q)) rows = rows.Where(p => p.Title.Contains(q) || p.Content.Contains(q));
        return Ok(await rows.AsNoTracking().OrderByDescending(p => p.UpdatedAt).ThenByDescending(p => p.Id).Skip(offset).Take(limit).ToListAsync(ct));
    }
    [HttpGet("pending")]
    public Task<IActionResult> Pending(int limit = 20, CancellationToken ct = default) => List(null, "queued", null, limit, 0, ct);
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct) =>
        await scope.Proposals().FirstOrDefaultAsync(p => p.Id == id, ct) is { } row ? Ok(row) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Create(AddProposal body, CancellationToken ct)
    {
        if (!await scope.Writable.ContainsAsync(body.ProjectId, ct)) return StatusCode(403);
        if (!await ValidEpic(body.ProjectId, body.TargetEpicId, body.AutoCreateTicket, ct)) return UnprocessableEntity(new { detail = "自动创建工单需要本项目中的目标 Epic" });
        var row = new Proposal
        {
            Title = body.Title.Trim(),
            ProjectId = body.ProjectId,
            Content = body.Content ?? "",
            AuthorId = actor.UserId,
            AutoCreateTicket = body.AutoCreateTicket,
            TargetEpicId = body.TargetEpicId
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, row);
    }
    private Task<bool> ValidEpic(int projectId, int? epicId, bool required, CancellationToken ct) =>
        epicId.HasValue ? db.Epics.AnyAsync(e => e.ProjectId == projectId && e.Id == epicId, ct) : Task.FromResult(!required);

    [HttpPatch("{id:int}")]
    public async Task<IActionResult> Edit(int id, EditProposal body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        if (p.Status == "cancelled") return UnprocessableEntity(new { detail = "此提案已取消" });
        if (body.TargetEpicId.HasValue || body.AutoCreateTicket.HasValue)
        {
            if (p.Status is "converged" or "ticket_preparing" or "ticket_created" or "story_created") return UnprocessableEntity();
            var epic = body.TargetEpicId ?? p.TargetEpicId;
            var auto = body.AutoCreateTicket ?? p.AutoCreateTicket;
            if (!await ValidEpic(p.ProjectId, epic, auto, ct)) return UnprocessableEntity();
            p.TargetEpicId = epic; p.AutoCreateTicket = auto;
        }
        if (body.Title != null || body.Content != null)
        {
            p.Title = body.Title?.Trim() ?? p.Title;
            p.Content = body.Content ?? p.Content;
            if (p.Status is "queued" or "analyzing" or "awaiting" or "answered" or "converged" or "ticket_preparing")
            {
                if (p.Status == "ticket_preparing")
                    await db.Set<ConversionRequest>().Where(r => r.ProposalId == id && (r.Status == "pending" || r.Status == "processing"))
                        .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "failed").SetProperty(r => r.Error, "提案已修改"), ct);
                ProposalWorkflow.Move(p, "pending");
            }
        }
        if (body.ConvergedSpec != null) p.ConvergedSpec = body.ConvergedSpec;
        p.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(p);
    }

    [HttpPut("{id:int}/status")]
    public async Task<IActionResult> Status(int id, ProposalStatusBody body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        if (!ProposalWorkflow.CanChange(p.Status, body.Status)) return BadRequest(new { detail = $"无法从 {p.Status} 变更为 {body.Status}" });
        var changed = p.Status != body.Status;
        ProposalWorkflow.Move(p, body.Status, body.Error);
        if (changed && body.Status == "queued") ProposalDispatch.Queue(db, p, "queued");
        if (body.Status == "converged" && p.AutoCreateTicket)
        {
            if (string.IsNullOrWhiteSpace(p.ConvergedSpec) || !await ValidEpic(p.ProjectId, p.TargetEpicId, true, ct)) return UnprocessableEntity();
            await TicketConversions.Enqueue(db, p, "auto_story", p.TargetEpicId, null, p.Title, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(p);
    }

    [HttpPost("{id:int}/claim")]
    public async Task<IActionResult> Claim(int id, ClaimBody? body, CancellationToken ct)
    {
        var row = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (row == null) return NotFound();
        if (!actor.IsAdmin && row.AuthorId != actor.UserId) return StatusCode(403);
        var agent = body?.Agent ?? "";
        var now = DateTime.UtcNow;
        var count = await db.Set<Proposal>().Where(p => p.Id == id && (p.Status == "queued" || p.Status == "answered"))
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, "analyzing").SetProperty(p => p.ClaimedBy, agent)
                .SetProperty(p => p.ClaimedAt, now).SetProperty(p => p.UpdatedAt, now), ct);
        if (count == 0) return Conflict(new { detail = "该提案已被认领或尚未就绪" });
        await db.Entry(row).ReloadAsync(ct);
        return Ok(row);
    }
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var existing = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (existing == null) return NotFound();
        if (!actor.IsAdmin && existing.AuthorId != actor.UserId) return StatusCode(403);
        var count = await db.Set<Proposal>().Where(p => p.Id == id).ExecuteDeleteAsync(ct);
        return count == 0 ? NotFound() : Ok(new { ok = true });
    }
}
public sealed record AddProposal(int ProjectId, [Required, MaxLength(300)] string Title, string? Content, bool AutoCreateTicket = false, int? TargetEpicId = null);
public sealed record EditProposal([MinLength(1), MaxLength(300)] string? Title, string? Content, string? ConvergedSpec, bool? AutoCreateTicket, int? TargetEpicId);
public sealed record ProposalStatusBody(string Status, string? Error);
public sealed record ClaimBody([MaxLength(100)] string? Agent);
