using AgentBoard.Domain.Common;
using AgentBoard.Domain.Entities;

namespace AgentBoard.Application.Board;

public static class TaskTransitions
{
    public static void Apply(TaskItem item, string target, string? reason)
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
}
