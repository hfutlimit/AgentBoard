namespace AgentBoard.Rebuild.Collaboration;

internal static class ProposalWorkflow
{
    private static readonly Dictionary<string, string[]> Transitions = new()
    {
        ["draft"] = ["queued", "cancelled"],
        ["pending"] = ["queued", "cancelled"],
        ["queued"] = ["analyzing", "draft", "failed", "pending", "cancelled"],
        ["analyzing"] = ["awaiting", "converged", "queued", "failed", "pending", "cancelled"],
        ["awaiting"] = ["answered", "converged", "failed", "pending", "cancelled"],
        ["answered"] = ["analyzing", "converged", "failed", "pending", "cancelled"],
        ["converged"] = ["story_created", "ticket_preparing", "analyzing", "pending"],
        ["ticket_preparing"] = ["ticket_created", "converged"],
        ["failed"] = ["queued", "draft", "pending", "cancelled"],
        ["story_created"] = [],
        ["ticket_created"] = [],
        ["cancelled"] = []
    };
    public static bool Known(string status) => Transitions.ContainsKey(status);
    public static bool CanChange(string from, string to) =>
        Known(to) && (from == to || Transitions.GetValueOrDefault(from, []).Contains(to));
    public static void Move(Proposal p, string status, string? error = null)
    {
        p.Status = status;
        p.UpdatedAt = DateTime.UtcNow;
        p.Error = status == "failed" ? error ?? "" : "";
        if (status != "analyzing") { p.ClaimedAt = null; p.ClaimedBy = ""; }
    }
}
