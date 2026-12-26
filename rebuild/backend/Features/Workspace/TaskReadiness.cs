using AgentBoard.Domain.Entities;
using AgentBoard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild.Workspace;

internal sealed record Blocker(int DependencyId, int TaskId, string Status, string Title);

internal static class TaskReadiness
{
    // Normalize both supported edge directions before filtering or paging.
    private sealed class Edge
    {
        public int Id { get; init; }
        public int Dependent { get; init; }
        public required TaskItem Prerequisite { get; init; }
    }

    private static IQueryable<Edge> OpenEdges(AppDbContext db) =>
        from edge in db.TaskDependencies
        where edge.DependencyType == "blocks" || edge.DependencyType == "blocked_by"
        join prerequisite in db.Tasks on (edge.DependencyType == "blocks" ? edge.DependsOnId : edge.TaskId) equals prerequisite.Id
        join dependent in db.Tasks on (edge.DependencyType == "blocks" ? edge.TaskId : edge.DependsOnId) equals dependent.Id
        where prerequisite.Status != "done" && dependent.ProjectId == prerequisite.ProjectId
        select new Edge { Id = edge.Id, Dependent = dependent.Id, Prerequisite = prerequisite };

    public static IQueryable<int> Waiting(AppDbContext db) =>
        OpenEdges(db).Select(e => e.Dependent);

    public static async Task<ILookup<int, Blocker>> ForPage(AppDbContext db, int[] ids, CancellationToken ct)
    {
        var rows = await OpenEdges(db).Where(e => ids.Contains(e.Dependent))
            .Select(e => new { e.Dependent, Blocker = new Blocker(e.Id, e.Prerequisite.Id,
                e.Prerequisite.Status, e.Prerequisite.Title) }).ToListAsync(ct);
        return rows.ToLookup(r => r.Dependent, r => r.Blocker);
    }
}
