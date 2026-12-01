using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api")]
public sealed class WorkflowRecoveryController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private static readonly string[] AgentErrors = ["Agent 命令无法启动", "Agent 调用失败", "Agent 调用异常", "无法启动", "Invocation", "找不到"];

    [HttpPost("proposals/reclaim-stale")]
    public async Task<IActionResult> Release(LeaseInput? body,CancellationToken ct)
    {
        if (!actor.IsAdmin) return StatusCode(403);
        int seconds=body?.LeaseSeconds??1800;
        var now=DateTime.UtcNow;
        var cutoff=now.AddSeconds(-seconds);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var stale=await db.Set<Proposal>().Where(p=>p.Status=="analyzing" && (p.ClaimedAt??p.UpdatedAt) < cutoff).ToListAsync(ct);
        foreach (var p in stale)
        {
            ProposalWorkflow.Move(p,"queued");
            ProposalDispatch.Queue(db,p,"reclaimed");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new {reclaimed=stale.Select(p=>p.Id),count=stale.Count,lease_seconds=seconds});
    }

    [HttpPost("proposals/recover-failed")]
    public async Task<IActionResult> Retry(RetryInput? body,CancellationToken ct)
    {
        if (!actor.IsAdmin) return StatusCode(403);
        int window=body?.WindowSeconds??120;
        int max=body?.MaxRetries??5;
        var cutoff=DateTime.UtcNow.AddSeconds(-window);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var candidates=await db.Set<Proposal>().Where(p=>p.Status=="failed" && p.UpdatedAt<=cutoff && p.AutoRetryCount<max).ToListAsync(ct);
        var ids=new List<int>();
        foreach (var p in candidates.Where(p=>AgentErrors.Any(s=>p.Error.Contains(s,StringComparison.Ordinal))))
        {
            ProposalWorkflow.Move(p,"queued");
            ProposalDispatch.Queue(db,p,"queued");
            p.AutoRetryCount++;
            ids.Add(p.Id);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new {recovered=ids,count=ids.Count,window_seconds=window,max_retries=max});
    }

    [HttpPost("ticket-requests/reclaim-stale"), HttpPost("admin/ticket-requests/reclaim-stale")]
    public async Task<IActionResult> ReleaseTickets(LeaseInput? body,CancellationToken ct)
    {
        if (!actor.IsAdmin) return StatusCode(403);
        int seconds=body?.LeaseSeconds??1800;
        var now=DateTime.UtcNow;
        var cutoff=now.AddSeconds(-seconds);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var stale=await db.Set<ConversionRequest>().Where(r=>r.Status=="processing" && r.UpdatedAt<cutoff).ToListAsync(ct);
        foreach (var r in stale)
        {
            r.Status="failed";r.Error=$"工单生成超过 {seconds} 秒";r.UpdatedAt=now;
        }
        var ids=stale.Select(r=>r.ProposalId).Distinct().ToArray();
        var proposals=await db.Set<Proposal>().Where(p=>ids.Contains(p.Id) && p.Status=="ticket_preparing").ToListAsync(ct);
        foreach (var p in proposals) ProposalWorkflow.Move(p,"converged");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new {reclaimed=stale.Select(r=>r.Id),count=stale.Count,lease_seconds=seconds});
    }
}
public sealed record LeaseInput([Range(0,int.MaxValue)] int? LeaseSeconds);
public sealed record RetryInput([Range(0,int.MaxValue)] int? WindowSeconds,[Range(1,int.MaxValue)] int? MaxRetries);
