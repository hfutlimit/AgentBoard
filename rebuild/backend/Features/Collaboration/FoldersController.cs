using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

[ApiController, Route("api/document-folders")]
public sealed class FoldersController(AppDbContext db, ICurrentUser actor) : ControllerBase
{
    private readonly ProjectScope scope = new(db, actor);
    [HttpGet]
    public async Task<IActionResult> List(int? project_id, CancellationToken ct) =>
        Ok(await db.DocumentFolders.Where(f => scope.Readable.Contains(f.ProjectId) &&
            (project_id == null || f.ProjectId == project_id)).OrderBy(f => f.Name).ToListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Add(AddFolder body, CancellationToken ct)
    {
        if (!await scope.Writable.ContainsAsync(body.ProjectId, ct)) return StatusCode(403);
        if (body.ParentId.HasValue && !await db.DocumentFolders.AnyAsync(f => f.Id == body.ParentId && f.ProjectId == body.ProjectId, ct))
            return UnprocessableEntity();
        var folder = new DocumentFolder
        {
            Name = body.Name.Trim(),
            ProjectId = body.ProjectId,
            ParentId = body.ParentId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.DocumentFolders.Add(folder);
        await db.SaveChangesAsync(ct);
        return StatusCode(201, folder);
    }

    [HttpPatch("{id:int}")]
    public async Task<IActionResult> Edit(int id, System.Text.Json.JsonElement body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var folder = await db.DocumentFolders.FirstOrDefaultAsync(f => f.Id == id && scope.Writable.Contains(f.ProjectId), ct);
        if (folder is null) return NotFound();
        if (body.TryGetProperty("name", out var field))
        {
            if (field.ValueKind != System.Text.Json.JsonValueKind.String) return UnprocessableEntity();
            var name = field.GetString()?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 300) return UnprocessableEntity();
            folder.Name = name;
        }
        if (body.TryGetProperty("parent_id", out var parent))
        {
            int? parentId = null;
            if (parent.ValueKind != System.Text.Json.JsonValueKind.Null)
            {
                if (parent.ValueKind != System.Text.Json.JsonValueKind.Number || !parent.TryGetInt32(out var n)) return UnprocessableEntity();
                parentId = n;
            }
            var map = await db.DocumentFolders.Where(f => f.ProjectId == folder.ProjectId).ToDictionaryAsync(f => f.Id, f => f.ParentId, ct);
            var seen = new HashSet<int> { id };
            for (var next = parentId; next is int key;)
            {
                if (!seen.Add(key) || !map.TryGetValue(key, out next)) return UnprocessableEntity(new { detail = "文件夹层级无效" });
            }
            folder.ParentId = parentId;
        }
        folder.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(folder);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var folder = await db.DocumentFolders.FirstOrDefaultAsync(f => f.Id == id && scope.Writable.Contains(f.ProjectId), ct);
        if (folder is null) return NotFound();
        await db.DocumentFolders.Where(f => f.ParentId == id).ExecuteUpdateAsync(set => set.SetProperty(f => f.ParentId, folder.ParentId), ct);
        await db.Documents.Where(d => d.FolderId == id).ExecuteUpdateAsync(set => set.SetProperty(d => d.FolderId, folder.ParentId), ct);
        db.Remove(folder);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true });
    }
}

public sealed record AddFolder(int ProjectId, [Required, MaxLength(300)] string Name, int? ParentId);
