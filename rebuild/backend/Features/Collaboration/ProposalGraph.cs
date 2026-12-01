using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

internal sealed record PlanNode(string Id, string Type, string Title, string Description);
internal sealed record PlanEdge(string Source, string Target, string Type = "blocks");
internal sealed record ProposalPlan(IReadOnlyList<PlanNode> Nodes, IReadOnlyList<PlanEdge> Edges);

internal static partial class ProposalGraph
{
    [GeneratedRegex(@"^\s*-\s*\[\s*\]\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex Checklist();
    public static ProposalPlan Plan(Proposal p)
    {
        var raw = string.IsNullOrWhiteSpace(p.ConvergedSpec) ? p.Content : p.ConvergedSpec;
        var devTitles = Checklist().Matches(raw).Select(m => m.Groups[1].Value.Trim()).Where(s => s.Length > 0).Distinct().ToList();
        if (devTitles.Count == 0) devTitles.Add("实现：" + p.Title);
        var nodes = new List<PlanNode> { new("design-1", "design", "设计：" + p.Title, $"Story 设计任务（{p.Title}）") };
        var edges = new List<PlanEdge>();
        foreach (var title in devTitles)
        {
            var id = "dev-" + nodes.Count;
            nodes.Add(new(id, "dev", title, title));
            edges.Add(new("design-1", id));
            edges.Add(new(id, "qa-1"));
        }
        nodes.Add(new("qa-1", "qa", "QA验收：" + p.Title, $"QA 验收任务（{p.Title}）"));
        return new(nodes, edges);
    }

    public static async Task<(Story Story, IReadOnlyList<TaskItem> Tasks)> Materialize(AppDbContext db, Proposal p,
        int epicId, string? title, bool active, CancellationToken ct)
    {
        if (p.StoryId.HasValue)
        {
            var existing = await db.Stories.SingleAsync(s => s.Id == p.StoryId, ct);
            return (existing, await db.Tasks.Where(t => t.StoryId == existing.Id).OrderBy(t => t.Id).ToListAsync(ct));
        }
        var now = DateTime.UtcNow;
        var story = new Story
        {
            Title = title?.Trim() ?? p.Title,
            EpicId = epicId,
            Status = active ? "confirmed" : "backlog",
            Description = string.IsNullOrWhiteSpace(p.ConvergedSpec) ? p.Content : p.ConvergedSpec,
            NeedsDesign = true,
            InKanban = active,
            CreatedAt = now
        };
        db.Stories.Add(story);
        await db.SaveChangesAsync(ct);
        var plan = Plan(p);
        var tasks = plan.Nodes.ToDictionary(n => n.Id, n => new TaskItem
        {
            StoryId = story.Id,
            ProjectId = p.ProjectId,
            Title = n.Title[..Math.Min(n.Title.Length, 300)],
            Description = n.Description,
            Type = n.Type,
            CreatedAt = now,
            UpdatedAt = now,
            OwnerUserId = p.AuthorId,
            CreatedByUserId = p.AuthorId
        });
        db.Tasks.AddRange(tasks.Values);
        await db.SaveChangesAsync(ct);
        db.TaskDependencies.AddRange(plan.Edges.Select(e => new TaskDependency
        {
            TaskId = tasks[e.Target].Id,
            DependsOnId = tasks[e.Source].Id,
            DependencyType = "blocks",
            CreatedAt = now
        }));
        p.StoryId = story.Id;
        ProposalWorkflow.Move(p, "story_created");
        await db.SaveChangesAsync(ct);
        return (story, tasks.Values.ToList());
    }
}

[ApiController, Route("api/proposals/{id:int}")]
public sealed class ProposalGraphController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);

    [HttpPost("convert")]
    public async Task<IActionResult> Convert(int id, ConvertStory body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var p = await scope.Proposals(true).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        if (!actor.IsAdmin && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == p.ProjectId && m.UserId == actor.UserId && m.Role == "owner", ct))
            return StatusCode(403);
        if (!p.StoryId.HasValue)
        {
            if (p.Status != "converged" || string.IsNullOrWhiteSpace(p.ConvergedSpec)) return BadRequest(new { detail = "需要已收敛的提案和非空规格" });
            if (!await db.Epics.AnyAsync(e => e.Id == body.EpicId && e.ProjectId == p.ProjectId, ct)) return BadRequest(new { detail = "目标 Epic 必须属于本项目" });
        }
        var (story, tasks) = await ProposalGraph.Materialize(db, p, body.EpicId, body.Title, false, ct);
        await tx.CommitAsync(ct);
        return Ok(new { proposal = p, story, tasks });
    }

    [HttpGet("task-graph/planned")]
    public async Task<IActionResult> Preview(int id, CancellationToken ct)
    {
        var p = await scope.Proposals().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        var plan = ProposalGraph.Plan(p);
        return Ok(new { proposal_id = id, p.Title, planned = true, nodes = plan.Nodes.Select(n => new { n.Id, n.Type, n.Title }), plan.Edges });
    }
    [HttpGet("task-graph")]
    public async Task<IActionResult> Persisted(int id, CancellationToken ct)
    {
        var p = await scope.Proposals().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (p == null) return NotFound();
        if (p.StoryId == null) return Ok(new { proposal_id = id, p.Title, planned = false, persisted = false, nodes = Array.Empty<object>(), edges = Array.Empty<object>() });
        var tasks = db.Tasks.Where(t => t.StoryId == p.StoryId);
        var ids = tasks.Select(t => t.Id);
        var edges = await db.TaskDependencies.Where(d => ids.Contains(d.TaskId) && ids.Contains(d.DependsOnId) && d.DependencyType == "blocks")
            .Select(d => new { source = d.DependsOnId, target = d.TaskId, type = d.DependencyType }).ToListAsync(ct);
        var nodes = await tasks.OrderBy(t => t.Id).Select(t => new { t.Id, t.Type, t.Title, t.Status, t.AssigneeId }).ToListAsync(ct);
        return Ok(new { proposal_id = id, p.Title, p.StoryId, planned = false, persisted = true, nodes, edges });
    }
}

public sealed record ConvertStory(int EpicId, [MaxLength(300)] string? Title);
