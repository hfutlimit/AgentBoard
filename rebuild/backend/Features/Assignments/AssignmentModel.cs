using System.Text.Json;
using AgentBoard.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Assignments;

public sealed class WorkAssignment
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public int? AgentRegistryId { get; set; }
    public int? UserId { get; set; }
    public string Source { get; set; } = "";
    public string Status { get; set; } = "active";
    public string? ActiveSlot { get; set; } = "active";
    public double? MatchScore { get; set; }
    public string MatchReason { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}

internal sealed class WorkApplication
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public int AgentRegistryId { get; set; }
    public int UserId { get; set; }
    public string Status { get; set; } = "pending";
    public string Reason { get; set; } = "{}";
    public double Score { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
}

internal sealed class ReviewBallot
{
    public int Id { get; set; }
    public string EntityType { get; set; } = "task";
    public int EntityId { get; set; }
    public int ReviewerUserId { get; set; }
    public int ReviewerAgentId { get; set; }
    public int Round { get; set; }
    public int? CommentId { get; set; }
    public string? Verdict { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class AssignmentEvent
{
    public int Id { get; set; }
    public string Event { get; set; } = "";
    public string EntityType { get; set; } = "task";
    public int EntityId { get; set; }
    public int? RefId { get; set; }
    public string? AgentId { get; set; }
    public string? PayloadJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PublishedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

internal sealed class WorkTransfer
{
    public int Id { get; set; }
    public string EntityType { get; set; } = "";
    public int EntityId { get; set; }
    public int ProjectId { get; set; }
    public int? FromOwnerUserId { get; set; }
    public int ToOwnerUserId { get; set; }
    public int ChangedByUserId { get; set; }
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class WorkOutcome
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public int ProjectId { get; set; }
    public int? AgentId { get; set; }
    public int? AgentRegistryId { get; set; }
    public int? AssignmentId { get; set; }
    public string? AgentRef { get; set; }
    public string TaskType { get; set; } = "dev";
    public double Score { get; set; }
    public string JudgeJson { get; set; } = "{}";
    public int? DurationS { get; set; }
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

internal static class AssignmentModel
{
    public static void Configure(ModelBuilder model)
    {
        var a = model.Entity<WorkAssignment>();
        a.ToTable("task_assignments"); a.HasIndex(x => new { x.TaskId, x.ActiveSlot }).IsUnique();
        a.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        var applications = model.Entity<WorkApplication>();
        applications.ToTable("task_applications"); applications.HasIndex(x => new { x.TaskId, x.AgentRegistryId }).IsUnique();
        applications.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        var votes = model.Entity<ReviewBallot>(); votes.ToTable("review_votes");
        votes.HasIndex(x => new {x.EntityType,x.EntityId,x.ReviewerAgentId}).IsUnique();
        votes.HasOne<TaskItem>().WithMany().HasForeignKey(x => x.EntityId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<AssignmentEvent>().ToTable("workflow_outbox").HasIndex(e=>new{e.PublishedAt,e.Id});
        model.Entity<WorkTransfer>().ToTable("owner_transfer_history");
        var outcomes=model.Entity<WorkOutcome>();outcomes.ToTable("task_outcome");outcomes.HasIndex(o=>o.TaskId).IsUnique();
        outcomes.HasOne<TaskItem>().WithMany().HasForeignKey(o=>o.TaskId).OnDelete(DeleteBehavior.Cascade);
        foreach (var type in new[]{typeof(WorkAssignment),typeof(WorkApplication),typeof(ReviewBallot),typeof(AssignmentEvent),typeof(WorkTransfer),typeof(WorkOutcome)})
            foreach (var prop in model.Entity(type).Metadata.GetProperties())
                prop.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(prop.Name));
        var task = model.Entity<TaskItem>();
        task.Property<string?>("ClaimedBy").HasColumnName("claimed_by"); task.Property<DateTime?>("ClaimedAt").HasColumnName("claimed_at");
        task.Property<int?>("ReviewerAgentId").HasColumnName("reviewer_agent_id");
        task.Property<bool>("NeedsHumanConfirmation").HasColumnName("needs_human_confirmation").HasDefaultValue(false);
        var story = model.Entity<Story>();
        story.Property<int?>("CreatedByUserId").HasColumnName("created_by_user_id");
        story.Property<int?>("OwnerUserId").HasColumnName("owner_user_id");
        story.Property<string?>("ClaimedBy").HasColumnName("claimed_by"); story.Property<DateTime?>("ClaimedAt").HasColumnName("claimed_at");
    }
}
