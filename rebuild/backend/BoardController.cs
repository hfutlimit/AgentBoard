using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using AgentBoard.Application.Abstractions;
using AgentBoard.Application.Board;
using AgentBoard.Application.Board.Dtos;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Assignments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api")]
public sealed class BoardController(AppDbContext db, IProjectAccessService access, IBoardProvider board, ICurrentUser actor) : ControllerBase
{
    public sealed class TaskInput
    {
        public string? Title { get; init; }
        public string? Type { get; init; }
        public string? Priority { get; init; }
        public string? Description { get; init; }
        public string? Spec { get; init; }
        public string? Status { get; init; }
        public string? StatusReason { get; init; }
        public string? Reason { get; init; }
        public int? ProjectId { get; init; }
        public int? StoryId { get; init; }
        public JsonElement AssigneeId { get; init; }
        public JsonElement SprintId { get; init; }
        public JsonElement DueDate { get; init; }
        public string? Labels { get; init; }
        public double? Estimate { get; init; }
        [Range(1, 5)] public int? Complexity { get; init; }
        public JsonElement NeededCapabilities { get; init; }
        public JsonElement DomainTags { get; init; }
        public string? AssignmentMode { get; init; }
        public int[]? TaskIds { get; init; }
        public bool ClearAssignee { get; init; }
        public bool ClearDueDate { get; init; }
    }
    public sealed record TextInput(string Text);

    [HttpGet("epics/{id:int}/stories")]
    public async Task<IActionResult> Stories(int id, CancellationToken ct, [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0)
    {
        await access.RequireEpicReadAsync(id, ct);
        return Ok(await db.Stories.Where(s => s.EpicId == id).OrderBy(s => s.Id).Skip(offset).Take(limit)
            .Select(s => new { s.Id, s.EpicId, s.Title, s.Description, s.Status, s.NeedsDesign, s.ReviewerId, s.ReviewRound, s.InKanban, s.CreatedAt }).ToListAsync(ct));
    }

    [HttpPost("epics/{id:int}/stories"), HttpPost("stories")]
    public async Task<IActionResult> CreateStory(int? id, int? epicId, StoryCreateRequest body, CancellationToken ct)
    {
        var parent = id ?? epicId ?? throw new InvalidValueException("epic id is required");
        await access.RequireEpicWriteAsync(parent, ct);
        var project = await db.Epics.Where(e => e.Id == parent).Select(e => e.ProjectId).SingleAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var story = await AddStory(project, parent, body, ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, story);
    }

    [HttpPost("projects/{id:int}/epics"), HttpPost("epics")]
    public async Task<IActionResult> CreateEpic(int? id, int? projectId, EpicCreateRequest body, CancellationToken ct)
    {
        var pid = id ?? projectId ?? throw new InvalidValueException("project id is required");
        await access.RequireProjectWriteAsync(pid, ct);
        var title = (body.Title ?? body.Name ?? "").Trim();
        if (title.Length is 0 or > 300) throw new InvalidValueException("title must be 1-300 characters");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var epic = new Epic { ProjectId = pid, Title = title, Description = body.Description ?? "", CreatedAt = DateTime.UtcNow };
        db.Epics.Add(epic);
        await db.SaveChangesAsync(ct);
        await AddStory(pid, epic.Id, new(title, epic.Description, true), ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, new EpicDto(epic.Id, pid, title, epic.Description, epic.Status, epic.CreatedAt));
    }

    private async Task<StoryDto> AddStory(int project, int epic, StoryCreateRequest input, CancellationToken ct)
    {
        var title = input.Title?.Trim() ?? "";
        if (title.Length is 0 or > 300) throw new InvalidValueException("title must be 1-300 characters");
        var now = DateTime.UtcNow;
        var story = new Story
        {
            EpicId = epic,
            Title = title,
            Description = input.Description ?? "",
            NeedsDesign = input.NeedsDesign ?? true,
            CreatedAt = now
        };
        db.Stories.Add(story);
        db.Entry(story).Property<int?>("CreatedByUserId").CurrentValue = actor.UserId;
        db.Entry(story).Property<int?>("OwnerUserId").CurrentValue = actor.UserId;
        await db.SaveChangesAsync(ct);
        TaskItem DefaultTask(string type, string label)
        {
            var name = label + title;
            return new TaskItem
            {
                StoryId = story.Id,
                ProjectId = project,
                Title = name[..Math.Min(name.Length, 300)],
                Type = type,
                OwnerUserId = actor.UserId,
                CreatedByUserId = actor.UserId,
                CreatedAt = now,
                UpdatedAt = now
            };
        }
        var design = story.NeedsDesign ? DefaultTask("design", "设计：") : null;
        var implementation = DefaultTask("dev", "实现：");
        if (design is not null) db.Tasks.Add(design);
        db.Tasks.Add(implementation);
        await db.SaveChangesAsync(ct);
        if (design is not null)
        {
            db.TaskDependencies.Add(new() { TaskId = implementation.Id, DependsOnId = design.Id, DependencyType = "blocks", CreatedAt = now });
            await db.SaveChangesAsync(ct);
        }
        return new(story.Id, epic, story.Title, story.Description, story.Status, story.NeedsDesign, story.ReviewerId,
            story.ReviewRound, story.InKanban, story.CreatedAt);
    }

    [HttpGet("projects/{id:int}/sprints")]
    public async Task<IActionResult> Sprints(int id, CancellationToken ct, [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0)
    {
        await access.RequireProjectReadAsync(id, ct);
        return Ok(await db.Sprints.Where(s => s.ProjectId == id).OrderByDescending(s => s.Id).Skip(offset).Take(limit)
            .Select(s => new { s.Id, s.ProjectId, s.Title, s.Goal, s.Status, s.StartDate, s.EndDate, s.CreatedAt }).ToListAsync(ct));
    }

    [HttpGet("tasks"), HttpGet("tasks/search")]
    public async Task<IActionResult> Tasks([FromQuery(Name = "project_id")] int? projectId, [FromQuery(Name = "story_id")] int? storyId,
        [FromQuery(Name = "sprint_id")] int? sprintId, [FromQuery(Name = "epic_id")] int? epicId,
        [FromQuery(Name = "assignee_id")] int? assigneeId, [FromQuery] string[] status, [FromQuery] string[] priority,
        string? type, string? q, [FromQuery(Name = "sort_by")] string? sortBy, [FromQuery(Name = "sort_order")] string? order,
        CancellationToken ct, [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0)
    {
        if (projectId.HasValue) await access.RequireProjectReadAsync(projectId.Value, ct);
        var uid = actor.UserId;
        var rows = db.Tasks.Where(t => actor.IsAdmin || db.ProjectMembers.Any(m => m.ProjectId == t.ProjectId && m.UserId == uid));
        if (projectId.HasValue) rows = rows.Where(t => t.ProjectId == projectId);
        if (epicId.HasValue) rows = rows.Where(t => db.Stories.Any(s => s.Id == t.StoryId && s.EpicId == epicId));
        if (storyId.HasValue) rows = rows.Where(t => t.StoryId == storyId);
        if (sprintId.HasValue) rows = rows.Where(t => t.SprintId == sprintId);
        if (assigneeId.HasValue) rows = rows.Where(t => t.AssigneeId == assigneeId);
        if (type is not null) rows = rows.Where(t => t.Type == type);
        if (status.Length > 0) rows = rows.Where(t => status.Contains(t.Status));
        if (priority.Length > 0) rows = rows.Where(t => priority.Contains(t.Priority));
        if (!string.IsNullOrWhiteSpace(q)) rows = rows.Where(t => t.Title.Contains(q) || t.Description.Contains(q) || t.Spec.Contains(q));
        var asc = order == "asc";
        rows = sortBy switch
        {
            "title" => asc ? rows.OrderBy(t => t.Title) : rows.OrderByDescending(t => t.Title),
            "status" => asc ? rows.OrderBy(t => t.Status) : rows.OrderByDescending(t => t.Status),
            "priority" => asc ? rows.OrderBy(t => t.Priority) : rows.OrderByDescending(t => t.Priority),
            "created_at" => asc ? rows.OrderBy(t => t.CreatedAt) : rows.OrderByDescending(t => t.CreatedAt),
            "updated_at" => asc ? rows.OrderBy(t => t.UpdatedAt) : rows.OrderByDescending(t => t.UpdatedAt),
            null or "id" => asc ? rows.OrderBy(t => t.Id) : rows.OrderByDescending(t => t.Id),
            _ => throw new InvalidValueException("unsupported sort_by")
        };
        return Ok((await rows.Skip(offset).Take(limit).ToListAsync(ct)).Select(WithExecutionFields));
    }

    [HttpGet("stories/{id:int}/tasks")]
    public async Task<IActionResult> StoryTasks(int id, CancellationToken ct, [FromQuery(Name = "sprint_id")] int? sprintId,
        [Range(1, 200)] int limit = 100, [Range(0, int.MaxValue)] int offset = 0)
    {
        await access.RequireStoryReadAsync(id, ct);
        var query = db.Tasks.Where(t => t.StoryId == id && (sprintId == null || t.SprintId == sprintId));
        var total = await query.CountAsync(ct);
        var page = await query.OrderBy(t => t.Id).Skip(offset).Take(limit).ToListAsync(ct);
        var ids = page.Select(t => t.Id).ToArray();
        var blockers = await (from dependency in db.TaskDependencies
                              join task in db.Tasks on dependency.DependsOnId equals task.Id
                              where ids.Contains(dependency.TaskId) && dependency.DependencyType == "blocks" && task.Status != "done"
                              select new { dependency.TaskId, blocker = new { dependency_id = dependency.Id, task_id = task.Id, task.Status, task.Title } }).ToListAsync(ct);
        var byTask = blockers.ToLookup(b => b.TaskId, b => b.blocker);
        return Ok(new
        {
            total,
            items = page.Select(t =>
        {
            var data = WithExecutionFields(t);
            data["blocked_by"] = byTask[t.Id].ToArray();
            data["ready"] = !byTask.Contains(t.Id);
            return data;
        })
        });
    }

    [HttpGet("tasks/{id:int}")]
    public async Task<IActionResult> TaskById(int id, CancellationToken ct)
    {
        await access.RequireTaskReadAsync(id, ct);
        return Ok(WithExecutionFields(await db.Tasks.SingleAsync(t => t.Id == id, ct)));
    }

    [HttpPost("stories/{story:int}/tasks"), HttpPost("tasks")]
    public async Task<IActionResult> CreateTask(int? story, [FromQuery(Name = "story_id")] int? queryStory, TaskInput body, CancellationToken ct)
    {
        var storyId = story ?? queryStory ?? body.StoryId ?? throw new InvalidValueException("story_id is required");
        await access.RequireStoryWriteAsync(storyId, ct);
        var projectId = await (from s in db.Stories join e in db.Epics on s.EpicId equals e.Id where s.Id == storyId select e.ProjectId).SingleAsync(ct);
        if (body.ProjectId.HasValue && body.ProjectId != projectId) throw new InvalidValueException("story belongs to another project");
        if (string.IsNullOrWhiteSpace(body.Title)) throw new InvalidValueException("title is required");
        var item = new TaskItem { ProjectId = projectId, StoryId = storyId, CreatedByUserId = actor.UserId, OwnerUserId = actor.UserId, CreatedAt = DateTime.UtcNow };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Assign(item, body, ct);
        db.Tasks.Add(item);
        await db.SaveChangesAsync(ct);
        Notify(item, null, "todo");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, WithExecutionFields(item));
    }

    [HttpPatch("tasks/{id:int}"), HttpPut("tasks/{id:int}/status")]
    public async Task<IActionResult> Edit(int id, TaskInput body, CancellationToken ct)
    {
        if (Request.Method == "PUT" && string.IsNullOrEmpty(body.Status)) throw new InvalidValueException("status is required");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await Update(id, body, ct);
        await tx.CommitAsync(ct);
        return Ok(WithExecutionFields(item));
    }

    [HttpPost("tasks/{id:int}/spec/append")]
    public async Task<IActionResult> Append(int id, TextInput body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Text)) throw new InvalidValueException("text is required");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.RequireTaskWriteAsync(id, ct);
        var item = await db.Tasks.SingleAsync(t => t.Id == id, ct);
        item.Spec += "\n" + body.Text;
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(Wire(item));
    }

    private static readonly Regex ChecklistItem = new(@"^\s*[-*]\s*\[\s*[ xX]\s*\]\s*(.*)$",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    [HttpPost("tasks/{id:int}/generate-subtasks")]
    public async Task<IActionResult> GenerateSubtasks(int id, CancellationToken ct)
    {
        await access.RequireTaskWriteAsync(id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var source = await db.Tasks.SingleAsync(t => t.Id == id, ct);
        var titles = (await db.Tasks.Where(t => EF.Property<int?>(t, "SourceSpecId") == id)
            .Select(t => t.Title).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var created = new List<TaskItem>();
        var now = DateTime.UtcNow;
        using var lines = new StringReader(source.Spec);
        while (lines.ReadLine() is { } line)
        {
            var match = ChecklistItem.Match(line);
            if (!match.Success) continue;
            var title = string.Concat(match.Groups[1].Value.Trim().EnumerateRunes().Take(300));
            if (title.Length == 0 || !titles.Add(title)) continue;
            var child = new TaskItem
            {
                Title = title, Description = title, ProjectId = source.ProjectId, StoryId = source.StoryId,
                OwnerUserId = source.OwnerUserId ?? source.CreatedByUserId, CreatedByUserId = source.CreatedByUserId,
                CreatedByAgentId = source.CreatedByAgentId, CreatedAt = now, UpdatedAt = now
            };
            db.Tasks.Add(child).Property("SourceSpecId").CurrentValue = id;
            created.Add(child);
        }
        if (created.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            source.Spec += "\n\n## 生成的子任务\n" + string.Join('\n', created.Select(t => $"- 子任务 #{t.Id}: {t.Title}")) + "\n";
            source.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Ok(created.Select(WithExecutionFields));
    }

    [HttpGet("tasks/{id:int}/status-history")]
    public async Task<IActionResult> History(int id, CancellationToken ct)
    {
        await access.RequireTaskReadAsync(id, ct);
        return Ok(await db.TaskStatusHistories.Where(h => h.TaskId == id).OrderByDescending(h => h.Id)
            .Select(h => new { h.Id, h.TaskId, h.FromStatus, h.ToStatus, h.ChangedBy, h.Reason, h.CreatedAt }).ToListAsync(ct));
    }

    [HttpPost("tasks/{id:int}/admin/force-complete")]
    public async Task<IActionResult> ForceComplete(int id, CancellationToken ct, [StringLength(500)] string reason = "manual_override")
    {
        if (!actor.IsAdmin) throw new ForbiddenException("administrator role required");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await db.Tasks.FindAsync([id], ct) ?? throw new NotFoundException("task not found");
        var prior = item.Status;
        if (prior is not ("todo" or "in_progress" or "blocked")) return BadRequest(new { detail = "task cannot be force-completed from its current status" });
        item.Status = "done"; item.PreviousStatus = null; item.StatusReason = "manual_override"; item.UpdatedAt = DateTime.UtcNow;
        db.TaskStatusHistories.Add(new()
        {
            TaskId = id,
            FromStatus = prior,
            ToStatus = "done",
            ChangedBy = actor.UserId,
            Reason = "admin force complete: " + reason,
            CreatedAt = item.UpdatedAt
        });
        await TaskAssignmentService.FinishAsync(db, item, ct);
        Notify(item, item.AssigneeId, prior);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(WithExecutionFields(item));
    }

    [HttpPatch("tasks/bulk"), HttpPost("tasks/bulk-update"), HttpPost("tasks/bulk-delete")]
    public async Task<IActionResult> Bulk(TaskInput body, CancellationToken ct)
    {
        if (body.TaskIds is not { Length: >= 1 and <= 100 } ids || ids.Distinct().Count() != ids.Length)
            throw new InvalidValueException("task_ids must contain 1-100 unique IDs");
        var delete = Request.Path.Value!.EndsWith("bulk-delete", StringComparison.Ordinal);
        var updated = new List<object>();
        var errors = new List<object>();
        foreach (var id in ids)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                if (delete) await board.DeleteTaskAsync(id, ct);
                else await Update(id, body, ct);
                await tx.CommitAsync(ct);
                updated.Add(new { task_id = id, ok = true });
            }
            catch (DomainException e)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                errors.Add(new { task_id = id, error = e.Message });
            }
        }
        return Ok(new Dictionary<string, object> { [delete ? "deleted" : "updated"] = updated, ["errors"] = errors });
    }

    private async Task<TaskItem> Update(int id, TaskInput input, CancellationToken ct)
    {
        await access.RequireTaskWriteAsync(id, ct);
        var item = await db.Tasks.SingleAsync(t => t.Id == id, ct);
        var oldStatus = item.Status;
        var oldAssignee = item.AssigneeId;
        await Assign(item, input, ct);
        if (input.Status is { } target && target != oldStatus)
        {
            ChangeStatus(item, target, input.StatusReason);
            if (target is "done" or "blocked" or "todo") await TaskAssignmentService.FinishAsync(db, item, ct);
            db.TaskStatusHistories.Add(new()
            {
                TaskId = id,
                FromStatus = oldStatus,
                ToStatus = target,
                ChangedBy = actor.UserId,
                Reason = input.Reason ?? "",
                CreatedAt = DateTime.UtcNow
            });
        }
        Notify(item, oldAssignee, oldStatus);
        await db.SaveChangesAsync(ct);
        return item;
    }

    private static void ChangeStatus(TaskItem item, string target, string? reason)
    {
        var canMove = (item.Status, target) switch
        {
            ("todo", "in_progress" or "blocked") or ("in_progress", "in_review" or "todo" or "blocked") or
            ("in_review", "done" or "in_progress" or "blocked") or ("done", "in_progress" or "blocked") or
            ("blocked", "in_progress" or "todo" or "in_review" or "done") => true,
            _ => false
        };
        if (!canMove) throw new IllegalTransitionException($"illegal transition: {item.Status} -> {target}");
        if (target == "done" && reason is not ("completed" or "withdrawn") ||
            target == "blocked" && reason is not ("blocked_by_other_ticket" or "pending_requirement_change" or "out_of_scope" or "duplicate" or "insufficient_agents" or "workflow_failed" or "workflow_cancelled" or "rework_limit_reached" or "legacy"))
            throw new IllegalTransitionException($"invalid status_reason for {target}");
        item.PreviousStatus = target == "blocked" ? item.Status : null;
        item.StatusReason = target is "blocked" or "done" ? reason : null;
        item.Status = target;
    }

    private async Task Assign(TaskItem item, TaskInput input, CancellationToken ct)
    {
        if (input.Type is not (null or "dev" or "bug" or "qa" or "design")) throw new InvalidValueException("invalid task type");
        if (input.Priority is not (null or "highest" or "high" or "medium" or "low" or "lowest")) throw new InvalidValueException("invalid priority");
        if (input.AssignmentMode is not (null or "claim" or "arbitrated")) throw new InvalidValueException("invalid assignment_mode");
        if (input.Title is not null && input.Title.Trim().Length is 0 or > 300) throw new InvalidValueException("title must be 1-300 characters");
        if (input.SprintId.ValueKind != JsonValueKind.Undefined)
        {
            var sid = ReadId(input.SprintId);
            if (sid is not null && !await db.Sprints.AnyAsync(s => s.Id == sid && s.ProjectId == item.ProjectId, ct))
                throw new InvalidValueException("sprint belongs to another project or does not exist");
            item.SprintId = sid;
        }
        if (input.ClearAssignee) item.AssigneeId = null;
        else if (input.AssigneeId.ValueKind != JsonValueKind.Undefined)
        {
            var assignee = ReadId(input.AssigneeId);
            if (assignee is int user && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == item.ProjectId && m.UserId == user, ct))
                throw new InvalidValueException("assignee must be a project member");
            item.AssigneeId = assignee;
        }
        if (input.ClearDueDate || input.DueDate.ValueKind == JsonValueKind.Null) item.DueDate = null;
        else if (input.DueDate.ValueKind != JsonValueKind.Undefined)
            item.DueDate = input.DueDate.ValueKind == JsonValueKind.String && DateTime.TryParse(input.DueDate.GetString(), out var date)
                ? date : throw new InvalidValueException("invalid due_date");
        item.Title = input.Title?.Trim() ?? item.Title;
        item.Description = input.Description ?? item.Description;
        item.Spec = input.Spec ?? item.Spec;
        item.Type = input.Type ?? item.Type;
        item.Priority = input.Priority ?? item.Priority;
        item.Labels = input.Labels ?? item.Labels;
        item.Estimate = input.Estimate ?? item.Estimate;
        item.Complexity = input.Complexity ?? item.Complexity;
        item.NeededCapabilities = ArrayValue(input.NeededCapabilities, item.NeededCapabilities);
        item.DomainTags = ArrayValue(input.DomainTags, item.DomainTags);
        item.AssignmentMode = input.AssignmentMode ?? item.AssignmentMode;
        item.UpdatedAt = DateTime.UtcNow;
    }
    private static int? ReadId(JsonElement input) => input.ValueKind == JsonValueKind.Null ? null :
        input.ValueKind == JsonValueKind.Number && input.TryGetInt32(out var id) && id > 0 ? id : throw new InvalidValueException("expected positive integer or null");
    private static string ArrayValue(JsonElement value, string previous) => value.ValueKind switch
    {
        JsonValueKind.Array => value.GetRawText(),
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Null or JsonValueKind.Undefined => previous,
        _ => throw new InvalidValueException("expected JSON array or string")
    };
    private void Notify(TaskItem task, int? previousAssignee, string previousStatus)
    {
        if (task.AssigneeId is not int uid || (previousAssignee == uid && previousStatus == task.Status)) return;
        var assigned = previousAssignee != uid;
        db.Notifications.Add(new Notification
        {
            UserId = uid,
            Type = assigned ? "task_assigned" : "status_changed",
            Title = assigned ? $"任务 #{task.Id} 已分配给你" : $"任务 #{task.Id} 状态已变更",
            Content = task.Title,
            Link = $"/task/{task.Id}",
            CreatedAt = DateTime.UtcNow
        });
    }

    private Dictionary<string, object?> WithExecutionFields(TaskItem task)
    {
        var wire = Wire(task);
        foreach (var field in new[] { "ClaimedBy", "ClaimedAt", "NeedsHumanConfirmation", "ReviewerAgentId", "SourceSpecId" })
            wire[JsonNamingPolicy.SnakeCaseLower.ConvertName(field)] = db.Entry(task).Property(field).CurrentValue;
        return wire;
    }

    internal static Dictionary<string, object?> Wire(TaskItem t) => new()
    {
        ["id"] = t.Id,
        ["project_id"] = t.ProjectId,
        ["story_id"] = t.StoryId,
        ["sprint_id"] = t.SprintId,
        ["title"] = t.Title,
        ["type"] = t.Type,
        ["priority"] = t.Priority,
        ["status"] = t.Status,
        ["description"] = t.Description,
        ["spec"] = t.Spec,
        ["status_reason"] = t.StatusReason,
        ["previous_status"] = t.PreviousStatus,
        ["assignee_id"] = t.AssigneeId,
        ["reviewer_id"] = t.ReviewerId,
        ["review_round"] = t.ReviewRound,
        ["created_by_user_id"] = t.CreatedByUserId,
        ["created_by_agent_id"] = t.CreatedByAgentId,
        ["owner_user_id"] = t.OwnerUserId,
        ["due_date"] = t.DueDate,
        ["labels"] = t.Labels,
        ["estimate"] = t.Estimate,
        ["complexity"] = t.Complexity,
        ["needed_capabilities"] = t.NeededCapabilities,
        ["domain_tags"] = t.DomainTags,
        ["assignment_mode"] = t.AssignmentMode,
        ["current_assignment_id"] = t.CurrentAssignmentId,
        ["created_at"] = t.CreatedAt,
        ["updated_at"] = t.UpdatedAt
    };
}
