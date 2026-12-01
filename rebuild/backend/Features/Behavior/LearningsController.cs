using System.Text.Json;
using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Behavior;

public sealed record LearningInput(string Category, string Summary, string Lesson,
    string? WorkType, int? AgentId, string[]? Tags, double Confidence = 1);

[ApiController, Route("api/projects/{projectId:int}/learnings")]
public sealed class LearningsController(AppDbContext db, IProjectAccessService access) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(int projectId, string? category, [FromQuery(Name="work_type")] string? type, CancellationToken ct)
    {
        await access.RequireProjectReadAsync(projectId, ct);
        var query = db.Set<ProjectLearning>().AsNoTracking().Where(x => x.ProjectId == projectId);
        if (!string.IsNullOrEmpty(category)) query = query.Where(x => x.Category == category);
        if (!string.IsNullOrEmpty(type)) query = query.Where(x => x.WorkType == type);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(50).ToListAsync(ct);
        return Ok(items.Select(x => new { x.Id, x.ProjectId, x.AgentId, x.WorkType, x.Category, x.Summary, x.Lesson,
            tags = JsonSerializer.Deserialize<string[]>(x.TagsJson), x.Confidence, x.CreatedAt }));
    }

    [HttpPost]
    public async Task<IActionResult> Create(int projectId, LearningInput body, CancellationToken ct)
    {
        await access.RequireProjectWriteAsync(projectId, ct);
        if (body.AgentId.HasValue && !await db.Agents.AnyAsync(a => a.Id == body.AgentId, ct)) return NotFound(new {detail="Agent not found"});
        var entry = new ProjectLearning {ProjectId=projectId, AgentId=body.AgentId, WorkType=body.WorkType,
            Category=body.Category, Summary=body.Summary, Lesson=body.Lesson, TagsJson=JsonSerializer.Serialize(body.Tags ?? []),
            Confidence=body.Confidence};
        db.Add(entry);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, new { status="ok", entry.Id });
    }
}
