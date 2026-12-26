using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api/documents")]
public sealed class DocumentRecordsController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);
    private static readonly HashSet<string> Types = ["memory", "plan", "knowledge", "design"];
    private static readonly Dictionary<string, string[]> Transitions = new()
    {
        ["draft"] = ["in_review"],
        ["in_review"] = ["approved", "cancelled", "draft"],
        ["approved"] = ["draft"],
        ["cancelled"] = []
    };

    [HttpGet]
    public async Task<IActionResult> List(int? project_id, int? epic_id, int? story_id, int? folder_id,
        int? author_id, string? type, string? status, string? q, string? sort,
        bool summary = false, bool root_only = false,
        [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0, CancellationToken ct = default)
    {
        if (type is not null && !Types.Contains(type) || status is not null && !Transitions.ContainsKey(status))
            return UnprocessableEntity(new { detail = "文档类型或状态无效" });
        if (sort is not (null or "" or "title" or "created" or "updated"))
            return UnprocessableEntity(new { detail = "文档排序无效" });
        var rows = scope.Documents().AsNoTracking();
        if (project_id.HasValue) rows = rows.Where(d => d.ProjectId == project_id);
        if (epic_id.HasValue) rows = rows.Where(d => d.EpicId == epic_id);
        if (story_id.HasValue) rows = rows.Where(d => d.StoryId == story_id);
        if (folder_id.HasValue) rows = rows.Where(d => d.FolderId == folder_id);
        if (root_only) rows = rows.Where(d => d.FolderId == null);
        if (author_id.HasValue) rows = rows.Where(d => d.AuthorId == author_id);
        if (!string.IsNullOrEmpty(type)) rows = rows.Where(d => d.Type == type);
        if (!string.IsNullOrEmpty(status)) rows = rows.Where(d => d.Status == status);
        var term = q?.Trim().ToLowerInvariant() ?? "";
        if (term.Length > 0)
        {
            rows = rows.Where(d => d.Title.ToLower().Contains(term) || d.Content.ToLower().Contains(term));
        }
        rows = sort switch
        {
            "title" => rows.OrderBy(d => d.Title).ThenByDescending(d => d.Id),
            "created" => rows.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id),
            _ => rows.OrderByDescending(d => d.UpdatedAt).ThenByDescending(d => d.Id)
        };
        var page = rows.Skip(offset).Take(limit);
        if (summary)
        {
            var matches = page.Select(d => new
            {
                Document = d,
                Match = term == "" ? 0 : d.Content.ToLower().IndexOf(term)
            });
            return Ok(await matches.Select(hit => new
            {
                hit.Document.Id,
                hit.Document.ProjectId,
                hit.Document.FolderId,
                hit.Document.Title,
                hit.Document.Type,
                hit.Document.Status,
                hit.Document.UpdatedAt,
                hit.Document.CurrentRevisionNumber,
                preview = hit.Document.Content.Substring(hit.Match > 36 ? hit.Match - 36 : 0, 144),
                author = db.Users.Where(u => u.Id == hit.Document.AuthorId).Select(u => u.Username).FirstOrDefault(),
                comment_count = db.DocumentComments.Count(c => c.DocumentId == hit.Document.Id)
            }).ToListAsync(ct));
        }
        return Ok(await page.ToListAsync(ct));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct) =>
        await scope.Documents().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } doc ? Ok(doc) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Create(CreateDocument body, CancellationToken ct)
    {
        if (!await scope.Writable.ContainsAsync(body.ProjectId, ct)) return StatusCode(403);
        if (!Types.Contains(body.Type) || !Transitions.ContainsKey(body.Status))
            return UnprocessableEntity(new { detail = "文档类型或状态无效" });
        if (!await ValidLinks(body.ProjectId, body.FolderId, body.EpicId, body.StoryId, ct))
            return UnprocessableEntity(new { detail = "文档关联项必须属于同一项目" });
        var doc = new Document
        {
            ProjectId = body.ProjectId,
            Title = body.Title.Trim(),
            Content = body.Content ?? "",
            Type = body.Type,
            Status = body.Status,
            AuthorId = actor.UserId,
            FolderId = body.FolderId,
            EpicId = body.EpicId,
            StoryId = body.StoryId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Documents.Add(doc);
        await db.SaveChangesAsync(ct);
        await DocumentHistory.Append(db, doc, doc.Title, doc.Content, "初始版本", actor, null, ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, doc);
    }

    [HttpPatch("{id:int}")]
    public async Task<IActionResult> Update(int id, UpdateDocument body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doc = await scope.Documents(true).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        if (body.ExpectedRevisionNumber is int expected && expected != doc.CurrentRevisionNumber)
            return Conflict(new { detail = new { code = "revision_conflict", current = doc.CurrentRevisionNumber } });
        if (body.Type is not null && !Types.Contains(body.Type)) return UnprocessableEntity();
        var folderId = body.HasFolderId ? body.FolderId : doc.FolderId;
        var epicId = body.HasEpicId ? body.EpicId : doc.EpicId;
        var storyId = body.HasStoryId ? body.StoryId : doc.StoryId;
        if (body.HasFolderId || body.HasEpicId || body.HasStoryId)
        {
            if (!await ValidLinks(doc.ProjectId, body.HasFolderId ? folderId : null,
                body.HasEpicId || body.HasStoryId ? epicId : null, body.HasEpicId || body.HasStoryId ? storyId : null, ct))
                return UnprocessableEntity(new { detail = "归档位置和关联项必须属于本项目" });
        }
        if (body.Title is not null && string.IsNullOrWhiteSpace(body.Title))
            return UnprocessableEntity(new { detail = "标题不能为空" });
        if (body.Status != null && doc.Status != body.Status && !Transitions.GetValueOrDefault(doc.Status, []).Contains(body.Status))
            return BadRequest(new { detail = "文档状态转换无效" });
        var previous = (doc.Title, doc.Content);
        if (body.Status != null) doc.Status = body.Status;
        if (body.Title is not null) doc.Title = body.Title.Trim();
        if (body.Content is not null) doc.Content = body.Content;
        if (body.Type is not null) doc.Type = body.Type;
        doc.FolderId = folderId;
        doc.EpicId = epicId;
        doc.StoryId = storyId;
        doc.UpdatedAt = DateTime.UtcNow;
        if (previous != (doc.Title, doc.Content))
            await DocumentHistory.Append(db, doc, doc.Title, doc.Content, "PATCH", actor, null, ct);
        else
            await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(doc);
    }

    private async Task<bool> ValidLinks(int projectId, int? folderId, int? epicId, int? storyId, CancellationToken ct) =>
        (!folderId.HasValue || await db.DocumentFolders.AnyAsync(f => f.Id == folderId && f.ProjectId == projectId, ct)) &&
        (!epicId.HasValue || await db.Epics.AnyAsync(e => e.Id == epicId && e.ProjectId == projectId, ct)) &&
        (!storyId.HasValue || await db.Stories.AnyAsync(s => s.Id == storyId && db.Epics.Any(e =>
            e.Id == s.EpicId && e.ProjectId == projectId && (epicId == null || e.Id == epicId)), ct));

    [HttpPut("{id:int}/status")]
    public async Task<IActionResult> SetStatus(int id, DocumentStatusChange body, CancellationToken ct)
    {
        var doc = await scope.Documents(true).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        if (doc.Status != body.Status && !Transitions.GetValueOrDefault(doc.Status, []).Contains(body.Status))
            return BadRequest(new { detail = $"无法从 {doc.Status} 变更为 {body.Status}" });
        doc.Status = body.Status;
        doc.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(doc);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await scope.Documents(true).AnyAsync(d => d.Id == id, ct)) return NotFound();
        await db.DocumentComments.Where(c => c.DocumentId == id).ExecuteDeleteAsync(ct);
        await db.DocumentRevisions.Where(r => r.DocumentId == id).ExecuteDeleteAsync(ct);
        await db.Documents.Where(d => d.Id == id).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }
}

public sealed record CreateDocument(int ProjectId, [Required, MaxLength(300)] string Title,
    string? Content, string Type = "plan", string Status = "draft", int? FolderId = null, int? EpicId = null, int? StoryId = null);
public sealed class UpdateDocument
{
    public int? ExpectedRevisionNumber { get; init; }
    [MinLength(1), MaxLength(300)] public string? Title { get; init; }
    public string? Content { get; init; }
    public string? Type { get; init; }
    public string? Status { get; init; }
    internal bool HasFolderId { get; private set; }
    internal bool HasEpicId { get; private set; }
    internal bool HasStoryId { get; private set; }
    public int? FolderId { get; init { field = value; HasFolderId = true; } }
    public int? EpicId { get; init { field = value; HasEpicId = true; } }
    public int? StoryId { get; init { field = value; HasStoryId = true; } }
}
public sealed record DocumentStatusChange(string Status);
