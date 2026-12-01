using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

internal static class TicketConversions
{
    public static async Task<ConversionRequest> Enqueue(AppDbContext db, Proposal p, string type, int? epicId,
        int? storyId, string title, CancellationToken ct)
    {
        var r = await db.Set<ConversionRequest>().FirstOrDefaultAsync(r => r.ProposalId == p.Id && r.Type == type, ct);
        if (r != null && r.Status != "failed") return r;
        if (r == null)
        {
            r = new ConversionRequest { ProposalId = p.Id, Type = type };
            db.Add(r);
        }
        r.Status = "pending"; r.Title = title; r.ParentEpicId = epicId; r.ParentStoryId = storyId;
        r.Error = ""; r.UpdatedAt = DateTime.UtcNow;
        ProposalWorkflow.Move(p, "ticket_preparing");
        await db.SaveChangesAsync(ct);
        ProposalDispatch.Workflow(db, "proposal.ticket_requested", "proposal", p.Id, r.Id, type == "auto_story");
        return r;
    }
}

[ApiController, Route("api")]
public sealed class TicketConversionsController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);

    [HttpGet("proposals/{id:int}/ticket-requests")]
    public async Task<IActionResult> List(int id, CancellationToken ct)
    {
        if (!await scope.Proposals().AnyAsync(p => p.Id == id, ct)) return NotFound();
        return Ok(await db.Set<ConversionRequest>().Where(r => r.ProposalId == id).OrderByDescending(r => r.Id).ToListAsync(ct));
    }
    [HttpGet("admin/ticket-requests/pending"), HttpGet("ticket-requests/pending")]
    public async Task<IActionResult> Pending([Range(1, 200)] int limit = 20, CancellationToken ct = default)
    {
        if (!actor.IsAdmin) return StatusCode(403);
        return Ok(await db.Set<ConversionRequest>().Where(r => r.Status == "pending").OrderBy(r => r.Id).Take(limit).ToListAsync(ct));
    }

    [HttpPost("proposals/{id:int}/ticket-requests")]
    public async Task<IActionResult> Create(int id, TicketInput body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        var row = await Prepare(p, body, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, row);
    }

    private async Task<ConversionRequest> Prepare(Proposal p, TicketInput input, CancellationToken ct)
    {
        var (epic, story) = await Parents(p, input, ct);
        var existing = await db.Set<ConversionRequest>().FirstOrDefaultAsync(r => r.ProposalId == p.Id && r.Type == input.Type, ct);
        if (existing != null && existing.Status != "failed") return existing;
        if (p.Status != "converged" || string.IsNullOrWhiteSpace(p.ConvergedSpec))
            throw new InvalidValueException("需要已收敛提案和非空规格才能生成工单");
        return await TicketConversions.Enqueue(db, p, input.Type, epic, story, input.Title ?? p.Title, ct);
    }

    private async Task<(int? Epic, int? Story)> Parents(Proposal p, TicketInput input, CancellationToken ct)
    {
        if (input.Type is "epic" or "auto") return (null, null);
        if (input.Type is not ("story" or "bug" or "task" or "auto_story")) throw new InvalidValueException("工单类型无效");
        var epicId = input.EpicId ?? (input.Type == "auto_story" ? p.TargetEpicId : null);
        if (!await db.Epics.AnyAsync(e => e.ProjectId == p.ProjectId && e.Id == epicId, ct))
            throw new InvalidValueException("需要本项目中的父级 Epic");
        if (input.Type is "story" or "auto_story") return (epicId, null);
        if (!await db.Stories.AnyAsync(s => s.EpicId == epicId && s.Id == input.StoryId, ct))
            throw new InvalidValueException("需要所选 Epic 下的父级 Story");
        return (epicId, input.StoryId);
    }

    [HttpPost("ticket-requests:execute"), HttpPost("proposals/{id:int}/ticket-requests/execute-by-type")]
    public async Task<IActionResult> Execute(int? id, TicketInput body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var proposalId = id ?? body.ProposalId;
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == proposalId, ct);
        if (p == null) return NotFound();
        ConversionRequest? r;
        if (body.RequestId.HasValue)
        {
            r = await db.Set<ConversionRequest>().FirstOrDefaultAsync(r => r.ProposalId == p.Id && r.Id == body.RequestId, ct);
            if (r == null) return NotFound();
            if (r.Type == "auto" && r.Status != "done")
            {
                if (body.Type is not ("story" or "task" or "epic")) return UnprocessableEntity();
                (r.ParentEpicId, r.ParentStoryId) = await Parents(p, body, ct);
                r.ResolvedType = body.Type;
            }
        }
        else r = await Prepare(p, body, ct);
        try
        {
            var result = await TicketExecution.Execute(db, p, r, ct);
            await tx.CommitAsync(ct);
            return Ok(result);
        }
        catch (TicketBusyException) { return Conflict(new { detail = "工单正在生成中" }); }
    }

    [HttpPost("ticket-requests/{rid:int}/{operation}"), HttpPost("proposals/{id:int}/ticket-requests/{rid:int}/{operation}")]
    public async Task<IActionResult> Change(int rid, string operation, int? id, [FromBody] TicketFailure? body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await db.Set<ConversionRequest>().FirstOrDefaultAsync(r => r.Id == rid && (id == null || r.ProposalId == id), ct);
        if (r == null) return NotFound();
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == r.ProposalId, ct);
        if (p == null) return NotFound();
        if (operation == "execute")
        {
            try
            {
                var result = await TicketExecution.Execute(db, p, r, ct);
                await tx.CommitAsync(ct);
                return Ok(result);
            }
            catch (TicketBusyException) { return Conflict(new { detail = "工单正在生成中" }); }
        }
        if (operation == "claim")
        {
            if (r.Status != "pending") return Conflict();
            r.Status = "processing";
        }
        else if (operation == "fail")
        {
            if (r.Status == "done") return Ok(r);
            r.Status = "failed";
            r.Error = body?.Error ?? "unspecified failure";
            if (p.Status == "ticket_preparing") ProposalWorkflow.Move(p, "converged");
        }
        else return NotFound();
        r.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(r);
    }
}
public sealed record TicketInput(string Type, int? EpicId, int? StoryId, [MaxLength(300)] string? Title, int? RequestId = null, int? ProposalId = null);
public sealed record TicketFailure(string? Error);