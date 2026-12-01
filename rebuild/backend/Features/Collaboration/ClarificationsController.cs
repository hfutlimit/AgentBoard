using System.ComponentModel.DataAnnotations;
using AgentBoard.Api.Realtime;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api")]
public sealed class ClarificationsController(AppDbContext db, ICurrentUser actor, IHubContext<ProposalHub> hub) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);

    [HttpGet("proposals/{id:int}/rounds")]
    public async Task<IActionResult> List(int id, CancellationToken ct)
    {
        if (!await scope.Proposals().AnyAsync(p => p.Id == id, ct)) return NotFound();
        return Ok(await db.Set<ClarificationRound>().AsNoTracking().Where(r => r.ProposalId == id)
            .OrderBy(r => r.RoundNo).Include(r => r.Questions.OrderBy(q => q.Seq)).ToListAsync(ct));
    }

    [HttpPost("proposals/{id:int}/questions")]
    public async Task<IActionResult> Ask(int id, AskBody body, CancellationToken ct)
    {
        if (body.Questions.Any(string.IsNullOrWhiteSpace)) return UnprocessableEntity();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        var number = body.Round ?? p.CurrentRound + 1;
        var rounds = db.Set<ClarificationRound>();
        var existing = await rounds.Include(r => r.Questions).FirstOrDefaultAsync(r => r.ProposalId == id && r.RoundNo == number, ct);
        if (existing != null) return StatusCode(201, new { round = existing, questions = existing.Questions });
        if (p.Status != "analyzing") return BadRequest(new { detail = "仅分析中的提案可以追加问题" });
        var round = new ClarificationRound
        {
            ProposalId = id,
            RoundNo = number,
            Summary = body.Summary ?? "",
            Agent = body.Agent ?? "",
            Questions = body.Questions.Select((question, i) => new ClarificationQuestion { ProposalId = id, Question = question.Trim(), Seq = i + 1 }).ToList()
        };
        rounds.Add(round);
        p.CurrentRound = Math.Max(p.CurrentRound, number);
        ProposalWorkflow.Move(p, "awaiting");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await hub.Clients.Group(ProposalHub.ProjectGroup(p.ProjectId)).SendAsync(ProposalHub.QuestionRaisedEvent,
            new ProposalQuestionRaisedNotification(id, p.ProjectId, number, "proposal", "questions"), ct);
        return StatusCode(201, new { round, questions = round.Questions });
    }

    [HttpPut("proposal-questions/{id:int}/answer"), HttpPut("proposals/{id:int}/answer")]
    public async Task<IActionResult> Answer(int id, AnswerBody body, CancellationToken ct)
    {
        if (!body.Unsure && string.IsNullOrWhiteSpace(body.Answer)) return UnprocessableEntity(new { detail = "请输入答复或选择暂不确定" });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Set<ClarificationQuestion>().FirstOrDefaultAsync(q => q.Id == id, ct);
        if (row == null) return NotFound();
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == row.ProposalId, ct);
        if (p == null) return NotFound();
        if (p.Status == "cancelled") return UnprocessableEntity();
        row.Answer = body.Answer?.Trim() ?? ""; row.Unsure = body.Unsure; row.AnsweredAt = row.UpdatedAt = DateTime.UtcNow; row.AnsweredBy = actor.UserId;
        await db.SaveChangesAsync(ct);
        if (p.Status == "awaiting" && await db.Set<ClarificationRound>().AnyAsync(r => r.Id == row.RoundId &&
            r.RoundNo == p.CurrentRound && !r.Questions.Any(q => q.AnsweredAt == null), ct))
        {
            ProposalWorkflow.Move(p, "answered");
            ProposalDispatch.Queue(db, p, "answered");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(row);
    }
}

public sealed record AskBody([Required, MinLength(1)] string[] Questions, [Range(1, int.MaxValue)] int? Round, string? Summary, [MaxLength(100)] string? Agent);
public sealed record AnswerBody(string? Answer, bool Unsure = false);
