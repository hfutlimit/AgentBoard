using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api")]
public sealed class DocumentDiscussionController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);
    [HttpGet("documents/{id:int}/comments")]
    public async Task<IActionResult> List(int id, CancellationToken ct)
    {
        if (!await scope.Documents().AnyAsync(d => d.Id == id, ct)) return NotFound();
        return Ok(await db.DocumentComments.AsNoTracking().Where(c => c.DocumentId == id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct));
    }

    [HttpGet("documents/{id:int}/comments/count")]
    public async Task<IActionResult> Count(int id, CancellationToken ct)
    {
        var count = await scope.Documents().Where(d => d.Id == id).Select(d => new
        {
            count = db.DocumentComments.Count(c => c.DocumentId == d.Id)
        }).SingleOrDefaultAsync(ct);
        return count is null ? NotFound() : Ok(count);
    }

    [HttpPost("documents/{id:int}/comments")]
    public async Task<IActionResult> Add(int id, CommentText body, CancellationToken ct)
    {
        if (!await scope.Documents(true).AnyAsync(d => d.Id == id, ct)) return NotFound();
        var comment = new DocumentComment
        {
            DocumentId = id,
            Content = body.Content.Trim(),
            Author = actor.Username ?? "",
            AuthorId = actor.UserId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.DocumentComments.Add(comment);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, comment);
    }

    [HttpPatch("document-comments/{id:int}")]
    public async Task<IActionResult> Edit(int id, CommentText body, CancellationToken ct) =>
        await Change(id, body.Content.Trim(), ct);
    [HttpDelete("document-comments/{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct) => await Change(id, null, ct);

    private async Task<IActionResult> Change(int id, string? content, CancellationToken ct)
    {
        var comment = await db.DocumentComments.FirstOrDefaultAsync(c => c.Id == id &&
            scope.Documents(true).Any(d => d.Id == c.DocumentId), ct);
        if (comment is null) return NotFound();
        if (!actor.IsAdmin && (actor.UserId == null || actor.UserId != comment.AuthorId)) return StatusCode(403);
        if (content is null) db.Remove(comment);
        else { comment.Content = content; comment.UpdatedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        return content is null ? Ok(new { ok = true }) : Ok(comment);
    }
}

public sealed record CommentText([Required] string Content);
