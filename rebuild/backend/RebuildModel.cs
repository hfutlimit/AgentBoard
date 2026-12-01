using AgentBoard.Rebuild.Collaboration;
using AgentBoard.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AgentBoard.Rebuild;

internal sealed class RebuildModelCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        Assignments.AssignmentModel.Configure(modelBuilder);
        CollaborationModel.Configure(modelBuilder);
        Behavior.BehaviorModel.Configure(modelBuilder);
        // The original read-only EF mappings relied on Alembic to create these
        // constraints. This host creates its own database and owns the cascades.
        modelBuilder.Entity<ProjectMember>().HasIndex(m => new { m.ProjectId, m.UserId }).IsUnique();
        modelBuilder.Entity<ProjectMember>().HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Epic>().HasOne<Project>().WithMany().HasForeignKey(e => e.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Story>().HasOne<Epic>().WithMany().HasForeignKey(s => s.EpicId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Sprint>().HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskItem>().HasOne<Project>().WithMany().HasForeignKey(t => t.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskItem>().HasOne<Story>().WithMany().HasForeignKey(t => t.StoryId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskItem>().HasOne<Sprint>().WithMany().HasForeignKey(t => t.SprintId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<TaskItem>().Property<string?>("AssignmentDeferredReason").HasColumnName("assignment_deferred_reason");
        modelBuilder.Entity<TaskItem>().Property<DateTime?>("AssignmentDeferredAt").HasColumnName("assignment_deferred_at");
        modelBuilder.Entity<TaskItem>().Property<int?>("SourceSpecId").HasColumnName("source_spec_id");
        modelBuilder.Entity<TaskItem>().HasOne<TaskItem>().WithMany().HasForeignKey("SourceSpecId").OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<TaskStatusHistory>().HasOne<TaskItem>().WithMany().HasForeignKey(h => h.TaskId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<StoryStatusHistory>().HasOne<Story>().WithMany().HasForeignKey(h => h.StoryId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskDependency>().HasOne<TaskItem>().WithMany().HasForeignKey(d => d.TaskId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskDependency>().HasOne<TaskItem>().WithMany().HasForeignKey(d => d.DependsOnId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<TaskDependency>().HasIndex(d => new { d.TaskId, d.DependsOnId }).IsUnique();
        modelBuilder.Entity<Comment>().HasOne<TaskItem>().WithMany().HasForeignKey(c => c.TaskId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Comment>().HasOne<Story>().WithMany().HasForeignKey(c => c.StoryId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Comment>().HasOne<Epic>().WithMany().HasForeignKey(c => c.EpicId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Comment>().Property<int?>("LinkedDocumentId").HasColumnName("linked_document_id");
        modelBuilder.Entity<Comment>().HasOne<Document>().WithMany().HasForeignKey("LinkedDocumentId").OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Attachment>().HasOne<TaskItem>().WithMany().HasForeignKey(a => a.TaskId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WebhookConfig>().HasOne<Project>().WithMany().HasForeignKey(h => h.ProjectId).OnDelete(DeleteBehavior.Cascade);
        var deliveries = modelBuilder.Entity<WebhookDelivery>();
        deliveries.ToTable("webhook_deliveries").HasIndex(d => new { d.FinishedAt, d.DueAt, d.Id });
        deliveries.HasOne<WebhookConfig>().WithMany().HasForeignKey(d => d.HookId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Document>().HasOne<Project>().WithMany().HasForeignKey(d => d.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Document>().HasOne<DocumentFolder>().WithMany().HasForeignKey(d => d.FolderId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Document>().HasOne<Story>().WithMany().HasForeignKey(d => d.StoryId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Document>().HasOne<Epic>().WithMany().HasForeignKey(d => d.EpicId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<DocumentFolder>().HasOne<Project>().WithMany().HasForeignKey(f => f.ProjectId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<DocumentFolder>().HasOne<DocumentFolder>().WithMany().HasForeignKey(f => f.ParentId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<DocumentRevision>().HasOne<Document>().WithMany().HasForeignKey(r => r.DocumentId).OnDelete(DeleteBehavior.Cascade);
        // Original snapshots may predate author attribution.
        modelBuilder.Entity<DocumentRevision>().Property(r => r.Author).IsRequired(false);
        modelBuilder.Entity<DocumentComment>().HasOne<Document>().WithMany().HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Cascade);
        var contents = modelBuilder.Entity<AttachmentContent>();
        contents.ToTable("attachment_contents").HasKey(a => a.AttachmentId);
        contents.HasOne<Attachment>().WithOne().HasForeignKey<AttachmentContent>(a => a.AttachmentId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ApiKey>().Property<DateTime?>("RevokedAt").HasColumnName("revoked_at");
        modelBuilder.Entity<ApiKey>().Property<DateTime?>("UpdatedAt").HasColumnName("updated_at");
        modelBuilder.Entity<ApiKey>().HasIndex(k => k.KeyHash).IsUnique();
        var run = modelBuilder.Entity<AgentRun>();
        run.Property<DateTime?>("LastProgressAt").HasColumnName("last_progress_at");
        run.Property<string?>("LastProgressNote").HasColumnName("last_progress_note");
        run.Property<bool>("IsStale").HasColumnName("is_stale");
        run.Property<string?>("LeaseWorkerId").HasColumnName("lease_worker_id");
        run.Property<DateTime?>("LeaseExpiresAt").HasColumnName("lease_expires_at");
        var events = modelBuilder.Entity<RunEventRecord>();
        events.ToTable("agent_run_events").HasIndex(e => new { e.RunId, e.Id });
        events.HasOne<AgentRun>().WithMany().HasForeignKey(e => e.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}
