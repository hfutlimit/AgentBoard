using System.Text.Json;
using AgentBoard.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Behavior;

internal sealed class BehaviorOverride
{
    public int Id { get; set; }
    public int? ProjectId { get; set; }
    public int? AgentId { get; set; }
    public string? WorkType { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public int PresetVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class ProjectLearning
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public int? AgentId { get; set; }
    public string? WorkType { get; set; }
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Lesson { get; set; } = "";
    public string TagsJson { get; set; } = "[]";
    public double Confidence { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

internal static class BehaviorModel
{
    public static void Configure(ModelBuilder model)
    {
        var overrides = model.Entity<BehaviorOverride>();
        overrides.ToTable("agent_behavior_configs");
        overrides.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        overrides.HasOne<Agent>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        overrides.HasIndex(x => new { x.ProjectId, x.AgentId, x.WorkType }).IsUnique();
        var learning = model.Entity<ProjectLearning>();
        learning.ToTable("learnings");
        learning.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        learning.HasOne<Agent>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.SetNull);
        learning.HasIndex(x => new { x.ProjectId, x.CreatedAt });
        foreach (var type in new[] { overrides.Metadata, learning.Metadata })
            foreach (var field in type.GetProperties())
                field.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(field.Name));
    }
}
