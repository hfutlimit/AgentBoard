using System.Text.Json;
using AgentBoard.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Collaboration;

public static class CollaborationModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ProposalOutboxEntry>().ToTable("proposal_delivery_outbox");
        var proposals = model.Entity<Proposal>();
        proposals.ToTable("proposals");
        proposals.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
        proposals.HasIndex(p => new { p.ProjectId, p.UpdatedAt });
        proposals.Property(p => p.Status).IsConcurrencyToken();
        var rounds = model.Entity<ClarificationRound>();
        rounds.ToTable("proposal_rounds");
        rounds.HasOne<Proposal>().WithMany().HasForeignKey(r => r.ProposalId).OnDelete(DeleteBehavior.Cascade);
        rounds.HasIndex(r => new { r.ProposalId, r.RoundNo }).IsUnique();
        var questions = model.Entity<ClarificationQuestion>();
        questions.ToTable("proposal_questions");
        questions.HasOne<ClarificationRound>().WithMany(r => r.Questions).HasForeignKey(q => q.RoundId).OnDelete(DeleteBehavior.Cascade);
        var tickets = model.Entity<ConversionRequest>();
        tickets.ToTable("proposal_ticket_requests");
        tickets.HasOne<Proposal>().WithMany().HasForeignKey(t => t.ProposalId).OnDelete(DeleteBehavior.Cascade);
        tickets.HasIndex(t => new { t.ProposalId, t.Type }).IsUnique();

        foreach (var entity in new[] { proposals.Metadata, rounds.Metadata, questions.Metadata, tickets.Metadata })
        {
            foreach (var property in entity.GetProperties())
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
        }

        // Preserve titles, authors and restore provenance in immutable document snapshots.
        var revisions = model.Entity<DocumentRevision>();
        revisions.Property<string>("Title").HasColumnName("title").HasDefaultValue("");
        revisions.Property<bool>("IsRestore").HasColumnName("is_restore");
        revisions.Property<int?>("RestoredFromRevision").HasColumnName("restored_from_revision");
        revisions.HasIndex(r => new { r.DocumentId, r.RevisionNumber }).IsUnique();
    }
}

public sealed class Proposal
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Status { get; set; } = "pending";
    public int CurrentRound { get; set; }
    public string ConvergedSpec { get; set; } = "";
    public int? StoryId { get; set; }
    public int? TargetEpicId { get; set; }
    public string TicketType { get; set; } = "";
    public int? TicketId { get; set; }
    public bool AutoCreateTicket { get; set; }
    public int? AuthorId { get; set; }
    public string Error { get; set; } = "";
    public int AutoRetryCount { get; set; }
    public string ClaimedBy { get; set; } = "";
    public DateTime? ClaimedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class ClarificationRound
{
    public int Id { get; set; }
    public int ProposalId { get; set; }
    public int RoundNo { get; set; }
    public string Summary { get; set; } = "";
    public string Agent { get; set; } = "";
    public List<ClarificationQuestion> Questions { get; set; } = [];
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class ClarificationQuestion
{
    public int Id { get; set; }
    public int ProposalId { get; set; }
    public int RoundId { get; set; }
    public int Seq { get; set; }
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public bool Unsure { get; set; }
    public int? AnsweredBy { get; set; }
    public DateTime? AnsweredAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class ConversionRequest
{
    public int Id { get; set; }
    public int ProposalId { get; set; }
    public string Type { get; set; } = "";
    public string ResolvedType { get; set; } = "";
    public int? ParentEpicId { get; set; }
    public int? ParentStoryId { get; set; }
    public string Title { get; set; } = "";
    public string Status { get; set; } = "pending";
    public int? TicketId { get; set; }
    public string Error { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
