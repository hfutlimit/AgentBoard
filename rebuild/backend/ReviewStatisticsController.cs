using AgentBoard.Application.Abstractions;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild.Assignments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgentBoard.Rebuild;

[ApiController, Route("api/review-stats")]
public sealed class ReviewStatisticsController(AppDbContext db, IProjectAccessService access) : ControllerBase
{
    private sealed record Bucket(int? Reviewer, string Status, int Round, int Count);

    private sealed record Totals(int Total, int Approved, int Rejected, int Pending, int Blocked);

    private static Totals Count(IEnumerable<Bucket> rows, string approved, string pending) =>
        new(rows.Sum(r => r.Count), rows.Where(r => r.Reviewer.HasValue && r.Status == approved).Sum(r => r.Count),
            rows.Where(r => r.Round > 0).Sum(r => r.Count), rows.Where(r => r.Status == pending).Sum(r => r.Count),
            rows.Where(r => r.Status == "blocked").Sum(r => r.Count));

    private static double AverageRound(IEnumerable<Bucket> rows)
    {
        var reviewed = rows.Where(r => r.Reviewer.HasValue || r.Round > 0).ToList();
        var count = reviewed.Sum(r => r.Count);
        return count == 0 ? 0 : Math.Round(reviewed.Sum(r => (double)r.Round * r.Count) / count, 2);
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery(Name = "project_id")] int projectId,
        [FromQuery(Name = "user_id")] int? userId, int days = 7, CancellationToken ct = default)
    {
        await access.RequireProjectReadAsync(projectId, ct);
        var stories = from s in db.Stories join e in db.Epics on s.EpicId equals e.Id where e.ProjectId == projectId select s;
        var tasks = db.Tasks.Where(t => t.ProjectId == projectId);
        var now = DateTime.UtcNow;
        days = Math.Max(0, days);
        if (days > 0)
        {
            var since = now.AddDays(-Math.Min(days, (int)(now - DateTime.MinValue).TotalDays));
            stories = stories.Where(s => s.CreatedAt >= since);
            tasks = tasks.Where(t => t.CreatedAt >= since);
        }
        if (userId.HasValue)
        {
            stories = stories.Where(s => s.ReviewerId == userId);
            tasks = tasks.Where(t => t.ReviewerId == userId);
        }

        var storyBuckets = await stories.GroupBy(s => new { s.ReviewerId, s.Status, s.ReviewRound })
            .Select(g => new Bucket(g.Key.ReviewerId, g.Key.Status, g.Key.ReviewRound, g.Count())).ToListAsync(ct);
        var taskBuckets = await tasks.GroupBy(t => new { t.ReviewerId, t.Status, t.ReviewRound })
            .Select(g => new Bucket(g.Key.ReviewerId, g.Key.Status, g.Key.ReviewRound, g.Count())).ToListAsync(ct);
        var storyTotals = Count(storyBuckets, "ready", "pending_review");
        var taskTotals = Count(taskBuckets, "done", "in_review");
        var rejected = storyTotals.Rejected + taskTotals.Rejected;
        var decided = rejected + storyTotals.Approved + taskTotals.Approved;

        var cutoff = now.AddMinutes(-30);
        var timeouts = await tasks.CountAsync(t => t.Status == "in_review" && t.ReviewerId.HasValue && t.UpdatedAt < cutoff, ct)
            + await stories.CountAsync(s => s.Status == "pending_review" && s.ReviewerId.HasValue && s.CreatedAt < cutoff
                && !db.Comments.Any(c => c.StoryId == s.Id && c.CreatedAt >= cutoff), ct);
        var reviewerIds = storyBuckets.Concat(taskBuckets).Where(r => r.Reviewer.HasValue).Select(r => r.Reviewer!.Value).Distinct().ToArray();
        var names = await db.Users.Where(u => reviewerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => string.IsNullOrEmpty(u.DisplayName) ? u.Username : u.DisplayName, ct);
        var storyByReviewer = storyBuckets.ToLookup(r => r.Reviewer);
        var taskByReviewer = taskBuckets.ToLookup(r => r.Reviewer);
        var reviewers = reviewerIds.Select(id =>
        {
            var s = Count(storyByReviewer[id], "ready", "pending_review");
            var t = Count(taskByReviewer[id], "done", "in_review");
            return new { user_id = id, name = names.GetValueOrDefault(id, $"user#{id}"), story_reviewed = s.Total,
                task_reviewed = t.Total, story_approved = s.Approved, story_rejected = s.Rejected, task_approved = t.Approved,
                task_rejected = t.Rejected };
        }).OrderByDescending(r => r.story_reviewed + r.task_reviewed).ThenBy(r => r.user_id);

        var majority = string.Equals(Environment.GetEnvironmentVariable("AGENTBOARD_REVIEW_MODE")?.Trim(), "majority", StringComparison.OrdinalIgnoreCase);
        var quorum = int.TryParse(Environment.GetEnvironmentVariable("AGENTBOARD_REVIEW_QUORUM"), out var n) && n is >= 1 and <= 9 ? n : 1;
        var votes = new List<object>();
        if (majority)
        {
            var pending = await stories.Where(s => s.Status == "pending_review").Select(s => new { kind = "story", s.Id, s.Title, s.Status })
                .Concat(tasks.Where(t => t.Status == "in_review").Select(t => new { kind = "task", t.Id, t.Title, t.Status }))
                .OrderBy(x => x.kind).ThenBy(x => x.Id).ToListAsync(ct);
            var pendingStories = pending.Where(e => e.kind == "story").Select(e => e.Id).ToArray();
            var pendingTasks = pending.Where(e => e.kind == "task").Select(e => e.Id).ToArray();
            var ballots = await db.Set<ReviewBallot>()
                .Where(b => b.EntityType == "story" && pendingStories.Contains(b.EntityId) || b.EntityType == "task" && pendingTasks.Contains(b.EntityId))
                .GroupBy(b => new { b.EntityType, b.EntityId }).Select(g => new { g.Key.EntityType, g.Key.EntityId,
                    approve = g.Count(b => b.Verdict == "approve"), reject = g.Count(b => b.Verdict == "reject") })
                .ToDictionaryAsync(b => (b.EntityType, b.EntityId), ct);
            foreach (var entry in pending)
            {
                var ballot = ballots.GetValueOrDefault((entry.kind, entry.Id));
                var approve = ballot?.approve ?? 0;
                var reject = ballot?.reject ?? 0;
                votes.Add(new { entry.kind, entry.Id, entry.Title, entry.Status, approve, reject, cast = approve + reject, quorum });
            }
        }
        return Ok(new { project_id = projectId, days, stories = storyTotals, tasks = taskTotals,
            rounds = new { avg_story_round = AverageRound(storyBuckets), avg_task_round = AverageRound(taskBuckets) },
            reject_rate = decided == 0 ? 0d : Math.Round((double)rejected / decided, 4), timeout_pending = timeouts,
            by_reviewer = reviewers, review_mode = majority ? "majority" : "single", review_quorum = quorum, votes, generated_at = now });
    }
}
