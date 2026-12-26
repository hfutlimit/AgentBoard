using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

internal static class DocumentHistory
{
    public static async Task Append(AppDbContext db, Document doc, string title, string content,
        string note, ICurrentUser actor, int? restoredFrom, CancellationToken ct)
    {
        var revision = new DocumentRevision
        {
            DocumentId = doc.Id,
            RevisionNumber = doc.CurrentRevisionNumber + 1,
            Author = actor.Username ?? "",
            AuthorId = actor.UserId,
            Content = content,
            ChangeNote = note.Trim(),
            CreatedAt = DateTime.UtcNow
        };
        var entry = db.DocumentRevisions.Add(revision);
        entry.Property("Title").CurrentValue = title;
        entry.Property("IsRestore").CurrentValue = restoredFrom.HasValue;
        entry.Property("RestoredFromRevision").CurrentValue = restoredFrom;
        await db.SaveChangesAsync(ct);
        doc.Title = title;
        doc.Content = content;
        doc.CurrentRevisionNumber = revision.RevisionNumber;
        doc.CurrentRevisionId = revision.Id;
        doc.UpdatedAt = revision.CreatedAt;
        await db.SaveChangesAsync(ct);
    }
}

[ApiController, Route("api/documents/{id:int}/revisions")]
public sealed class DocumentHistoryController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);
    private IQueryable<DocumentRevision> Visible(int id) =>
        db.DocumentRevisions.Where(r => r.DocumentId == id && scope.Documents().Any(d => d.Id == id));
    private static IQueryable<RevisionSnapshot> Snapshots(IQueryable<DocumentRevision> source) =>
        source.Select(r => new RevisionSnapshot(r.Id, r.DocumentId, r.RevisionNumber, EF.Property<string>(r, "Title"),
            r.Content, r.AuthorId, r.Author, r.ChangeNote, EF.Property<bool>(r, "IsRestore"),
            EF.Property<int?>(r, "RestoredFromRevision"), r.CreatedAt));

    [HttpGet]
    public async Task<IActionResult> List(int id, int limit = 50, int offset = 0, bool summary = false, CancellationToken ct = default)
    {
        if (!await scope.Documents().AnyAsync(d => d.Id == id, ct)) return NotFound();
        var page = Visible(id).AsNoTracking().OrderByDescending(r => r.RevisionNumber)
            .Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 200));
        if (summary)
        {
            return Ok(await page.Select(r => new
            {
                r.Id,
                r.RevisionNumber,
                r.ChangeNote,
                r.Author,
                r.CreatedAt,
                restored_from_revision = EF.Property<int?>(r, "RestoredFromRevision")
            }).ToListAsync(ct));
        }
        return Ok(await Snapshots(page).ToListAsync(ct));
    }

    [HttpGet("{number:int}")]
    public async Task<IActionResult> Get(int id, int number, CancellationToken ct) =>
        await Snapshots(Visible(id).Where(r => r.RevisionNumber == number)).FirstOrDefaultAsync(ct) is { } revision ? Ok(revision) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Save(int id, SaveSnapshot body, CancellationToken ct)
    {
        if (body.Title is null && body.Content is null)
            return UnprocessableEntity(new { detail = "需要提供标题或正文" });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doc = await scope.Documents(true).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        if (doc.CurrentRevisionNumber != body.ExpectedRevisionNumber)
            return Conflict(new { detail = new { code = "revision_conflict", message = "文档已更新，请核对最新版本。", expected = body.ExpectedRevisionNumber, current = doc.CurrentRevisionNumber } });
        var title = body.Title?.Trim() ?? doc.Title;
        var content = body.Content ?? doc.Content;
        if (string.IsNullOrWhiteSpace(title)) return UnprocessableEntity();
        if (doc.Title == title && doc.Content == content) return Ok(doc);
        await DocumentHistory.Append(db, doc, title, content, body.ChangeNote, actor, null, ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, doc);
    }

    [HttpPost("restore")]
    public async Task<IActionResult> Restore(int id, RestoreSnapshot body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var doc = await scope.Documents(true).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return NotFound();
        if (doc.CurrentRevisionNumber != body.ExpectedRevisionNumber)
            return Conflict(new { detail = new { code = "revision_conflict", current = doc.CurrentRevisionNumber,
                message = "已有新版本，请先比较变更再恢复。" } });
        var rev = await Snapshots(Visible(id).Where(r => r.RevisionNumber == body.RevisionNumber)).FirstOrDefaultAsync(ct);
        if (rev is null) return NotFound();
        await DocumentHistory.Append(db, doc, string.IsNullOrWhiteSpace(rev.Title) ? doc.Title : rev.Title,
            rev.Content, $"回滚自 r{rev.RevisionNumber}：{body.ChangeNote.Trim()}", actor, rev.RevisionNumber, ct);
        await tx.CommitAsync(ct);
        return Ok(doc);
    }
}

public sealed record SaveSnapshot([Required] int? ExpectedRevisionNumber, [MaxLength(300)] string? Title,
    string? Content, [Required, MaxLength(500)] string ChangeNote);
public sealed record RestoreSnapshot(int RevisionNumber, [Required] int? ExpectedRevisionNumber, [Required, MaxLength(500)] string ChangeNote);
internal sealed record RevisionSnapshot(int Id, int DocumentId, int RevisionNumber, string Title,
    string Content, int? AuthorId, string? Author, string? ChangeNote, bool IsRestore, int? RestoredFromRevision, DateTime CreatedAt);
