using AgentBoard.Application.Abstractions;
using AgentBoard.Application.Board;
using AgentBoard.Application.Board.Dtos;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

internal sealed class AttachmentContent
{
    public int AttachmentId { get; set; }
    public byte[] Bytes { get; set; } = [];
}

[ApiController, Route("api")]
public sealed class TaskResourcesController(AppDbContext db, IBoardProvider board, IProjectAccessService access) : ControllerBase
{
    private const int MaxAttachmentBytes = 10 * 1024 * 1024;
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png","image/jpeg","image/gif","image/webp","application/pdf","text/plain","text/markdown","text/csv",
        "application/json","application/zip","application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };

    [HttpPost("tasks/{id:int}/attachments"), RequestFormLimits(MultipartBodyLengthLimit = MaxAttachmentBytes + 65536)]
    public async Task<IActionResult> Upload(int id, IFormFile file, CancellationToken ct)
    {
        await access.RequireTaskWriteAsync(id, ct);
        if (file.Length > MaxAttachmentBytes) throw new InvalidValueException("file exceeds 10 MB limit");
        if (!Types.Contains(file.ContentType)) throw new InvalidValueException("unsupported MIME type");
        using var stream = new MemoryStream((int)file.Length);
        await file.CopyToAsync(stream, ct);
        var attachment = new Attachment
        {
            TaskId = id,
            Filename = Guid.NewGuid().ToString("N"),
            OriginalName = Path.GetFileName(file.FileName),
            MimeType = file.ContentType,
            Size = (int)file.Length,
            CreatedAt = DateTime.UtcNow
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);
        db.Add(new AttachmentContent { AttachmentId = attachment.Id, Bytes = stream.ToArray() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, new
        {
            attachment.Id,
            attachment.TaskId,
            attachment.Filename,
            attachment.OriginalName,
            attachment.MimeType,
            attachment.Size,
            attachment.CreatedAt
        });
    }

    [HttpGet("attachments/{id:int}")]
    public async Task<IActionResult> Download(int id, CancellationToken ct)
    {
        await access.RequireAttachmentReadAsync(id, ct);
        var attachment = await db.Attachments.SingleAsync(a => a.Id == id, ct);
        var bytes = await db.Set<AttachmentContent>().Where(a => a.AttachmentId == id).Select(a => a.Bytes).SingleOrDefaultAsync(ct);
        return bytes is null ? NotFound(new { detail = "attachment contents missing" }) : File(bytes, attachment.MimeType, attachment.OriginalName);
    }

    [HttpDelete("attachments/{id:int}")]
    public async Task<IActionResult> Remove(int id, CancellationToken ct) =>
        await board.DeleteAttachmentAsync(id, ct) ? Ok(new { ok = true }) : NotFound(new { detail = "attachment not found" });

    [HttpPost("tasks/{id:int}/dependencies")]
    public async Task<IActionResult> AddDependency(int id, [FromQuery(Name = "depends_on_id")] int? target,
        [FromQuery(Name = "dependency_type")] string? type,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] DependencyCreateRequest? body,
        CancellationToken ct)
    {
        target ??= body?.DependsOnId;
        type ??= body?.DependencyType ?? "blocks";
        if (type is not ("blocks" or "blocked_by" or "relates_to")) throw new InvalidValueException("unknown dependency type");
        await access.RequireTaskWriteAsync(id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.TaskDependencies.AnyAsync(d => d.TaskId == id && d.DependsOnId == target, ct))
            throw new DuplicateException("dependency already exists");
        var created = await board.AddTaskDependencyAsync(id, target, type, ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, created);
    }

    [HttpGet("tasks/{id:int}/dependencies")]
    public async Task<IActionResult> Dependencies(int id, CancellationToken ct)
    {
        await access.RequireTaskReadAsync(id, ct);
        var visible = await access.GetAccessibleProjectIdsAsync(ct);
        var edges = await db.TaskDependencies.AsNoTracking().Where(d => d.TaskId == id || d.DependsOnId == id).ToListAsync(ct);
        var ids = edges.Select(d => d.TaskId == id ? d.DependsOnId : d.TaskId).ToArray();
        var query = db.Tasks.AsNoTracking().Where(t => ids.Contains(t.Id));
        if (visible is not null) query = query.Where(t => visible.Contains(t.ProjectId));
        var tasks = await query.ToDictionaryAsync(t => t.Id, ct);
        var related = edges.Select(d => new { d, other = d.TaskId == id ? d.DependsOnId : d.TaskId })
            .Where(e => tasks.ContainsKey(e.other)).ToArray();
        return Ok(new
        {
            blockers = related.Where(e => e.d.TaskId == id).Select(e => new { e.d.Id, task_id = e.other, type = e.d.DependencyType, task = BoardController.Wire(tasks[e.other]) }),
            blocked_by = related.Where(e => e.d.DependsOnId == id).Select(e => new { e.d.Id, task_id = e.other, type = e.d.DependencyType, task = BoardController.Wire(tasks[e.other]) })
        });
    }
}
