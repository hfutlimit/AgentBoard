using System.ComponentModel.DataAnnotations;
using AgentBoard.Application.Abstractions;
using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Assignments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/projects/{project:int}/members")]
public sealed class MemberManagementController(AppDbContext db, IProjectAccessService access, ICurrentUser actor) : ControllerBase
{
    public sealed record Invite(int? UserId, string? Username, string? Role);
    public sealed record RoleChange([Required] string Role);

    [HttpPost]
    public async Task<IActionResult> Add(int project, Invite body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.RequireProjectOwnerAsync(project, ct);
        if (body.UserId is null && string.IsNullOrWhiteSpace(body.Username)) return BadRequest(new { detail = "username or user_id required" });
        var user = await db.Users.FirstOrDefaultAsync(u => body.UserId != null ? u.Id == body.UserId : u.Username == body.Username, ct)
            ?? throw new NotFoundException("user not found");
        if (await db.ProjectMembers.AnyAsync(m => m.ProjectId == project && m.UserId == user.Id, ct))
            throw new DuplicateException("user is already a project member");
        var role = body.Role ?? "member";
        if (!ValidRole(role)) return UnprocessableEntity(new { detail = "role must be owner or member" });
        var row = new ProjectMember { ProjectId = project, UserId = user.Id, Role = role, JoinedAt = DateTime.UtcNow };
        db.Add(row);
        var name = await db.Projects.Where(p => p.Id == project).Select(p => p.Name).SingleAsync(ct);
        Notify(user.Id, project, "project_invite", $"项目邀请：{name}", $"你已被邀请加入项目「{name}」，角色：{role}。");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return StatusCode(201, new { row.Id, row.ProjectId, row.UserId, row.Role, row.JoinedAt, user.Username });
    }

    [HttpPatch("{id:int}")]
    public async Task<IActionResult> SetRole(int project, int id, RoleChange input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.RequireProjectOwnerAsync(project, ct);
        var member = await Find(project, id, ct);
        if (!ValidRole(input.Role)) return UnprocessableEntity(new { detail = "role must be owner or member" });
        if (member.Role == "owner" && input.Role != "owner" && await OtherOwner(project, id, ct) is null)
            return UnprocessableEntity(new { detail = "cannot demote the last project owner" });
        member.Role = input.Role;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { member.Id, member.ProjectId, member.UserId, member.Role, member.JoinedAt });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Remove(int project, int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await access.RequireProjectOwnerAsync(project, ct);
        var member = await Find(project, id, ct);
        var receiver = await OtherOwner(project, id, ct);
        if (member.Role == "owner" && receiver is null) return UnprocessableEntity(new { detail = "cannot remove the last project owner" });
        var tasks = await db.Tasks.Where(t => t.ProjectId == project && t.OwnerUserId == id).ToListAsync(ct);
        var stories = await (from story in db.Stories
                             join epic in db.Epics on story.EpicId equals epic.Id
                             where epic.ProjectId == project && EF.Property<int?>(story, "OwnerUserId") == id
                             select story).ToListAsync(ct);
        if (tasks.Count + stories.Count > 0)
        {
            if (receiver is not int target) return UnprocessableEntity(new { detail = "owned work requires another project owner" });
            foreach (var task in tasks) { task.OwnerUserId = target; Record("task", task.Id, target); }
            foreach (var story in stories) { db.Entry(story).Property("OwnerUserId").CurrentValue = target; Record("story", story.Id, target); }
            Notify(target, project, "owner_transferred", "成员移除后工作已移交", $"{tasks.Count} 项任务与 {stories.Count} 个故事已移交给你。");
        }
        var assigned = await db.Tasks.Where(t => t.ProjectId == project && t.AssigneeId == id).ToListAsync(ct);
        foreach (var task in assigned)
        {
            if (task.Status != "done") await TaskAssignmentService.ReleaseAsync(db, task, ct);
            task.AssigneeId = null;
            task.UpdatedAt = DateTime.UtcNow;
        }
        db.Remove(member);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(new { ok = true, removed = true, unassigned_tasks = assigned.Count, transferred_tasks = tasks.Count, transferred_stories = stories.Count, receiver });

        void Record(string kind, int entity, int target) => db.Add(new WorkTransfer
        {
            EntityType = kind,
            EntityId = entity,
            ProjectId = project,
            FromOwnerUserId = id,
            ToOwnerUserId = target,
            ChangedByUserId = actor.UserId!.Value,
            Reason = "member_removed"
        });
    }

    private static bool ValidRole(string role) => role is "owner" or "member";
    private async Task<ProjectMember> Find(int project, int id, CancellationToken ct) =>
        await db.ProjectMembers.SingleOrDefaultAsync(m => m.ProjectId == project && m.UserId == id, ct) ?? throw new NotFoundException("member not found");
    private Task<int?> OtherOwner(int project, int id, CancellationToken ct) => db.ProjectMembers
        .Where(m => m.ProjectId == project && m.UserId != id && m.Role == "owner").OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
        .Select(m => (int?)m.UserId).FirstOrDefaultAsync(ct);
    private void Notify(int user, int project, string type, string title, string content) => db.Add(new Notification
    {
        UserId = user,
        Type = type,
        Title = title,
        Content = content,
        Link = $"/project/{project}",
        CreatedAt = DateTime.UtcNow
    });
}
