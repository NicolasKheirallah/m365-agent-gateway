namespace M365Gateway.Infrastructure.WorkIq;

public enum WorkIqToolDecision
{
    /// <summary>Callable by the client in this slice.</summary>
    Allowed,

    /// <summary>Callable only while its preview flag is on.</summary>
    AllowedPreview,

    /// <summary>Documented, but not reviewed for exposure yet.</summary>
    Deferred,

    /// <summary>Mutates data or runs actions. Never exposed in this slice.</summary>
    Refused,

    /// <summary>Not in the reviewed table. Never callable, even if a server advertises it.</summary>
    Unreviewed,
}

public sealed record WorkIqToolReview(string Name, WorkIqToolDecision Decision, string Reason);

/// <summary>
/// AGW-WIQ-003: the pinned allowlist. The names are the ones Microsoft Learn lists in the Work IQ MCP overview and tool
/// reference (checked 2026-12-20). The client calls only names whose decision is Allowed or AllowedPreview, and never
/// uses a tools/list result to decide what to call. Schema hashes are not pinned: that needs a live capture first.
/// </summary>
public static class WorkIqToolCatalog
{
    public const string Ask = "ask";
    public const string Retrieve = "retrieve";

    public static IReadOnlyList<WorkIqToolReview> Reviewed { get; } =
    [
        new(Ask, WorkIqToolDecision.Allowed,
            "Asks a Copilot question. Learn lists it with the delegated WorkIQAgent.Ask scope. Its answer is grounded in tenant data and is untrusted."),
        new(Retrieve, WorkIqToolDecision.AllowedPreview,
            "Searches grounding content. Learn lists it as public preview, so it needs Gateway:WorkIqRetrieve:Enabled."),
        new("fetch", WorkIqToolDecision.Deferred,
            "Reads Graph paths. Learn does not say which delegated scope gates each path, and sanitization covers only some mail and calendar fields."),
        new("fetch_blob", WorkIqToolDecision.Deferred,
            "Returns binary content. Learn does not state the scope for each path, and the default limit is 4 MB per path."),
        new("create_entity", WorkIqToolDecision.Refused,
            "Creates data. Learn disables mutations by default and tenant policy must allow them. No mutation path is exposed in this slice."),
        new("update_entity", WorkIqToolDecision.Refused,
            "Updates data. Learn disables mutations by default and tenant policy must allow them. No mutation path is exposed in this slice."),
        new("delete_entity", WorkIqToolDecision.Refused,
            "Deletes data. Learn disables mutations by default and tenant policy must allow them. No deletion path is exposed in this slice."),
        new("do_action", WorkIqToolDecision.Refused,
            "Runs actions such as sending mail. Learn disables mutations by default and tenant policy must allow them. No action path is exposed in this slice."),
        new("call_function", WorkIqToolDecision.Deferred,
            "Calls Graph functions and connector reads. Learn names the target parameter functionUrl in its table and parentUrl in its example, so the shape is unconfirmed."),
        new("list_agents", WorkIqToolDecision.Deferred,
            "Lists agents for ask. Not needed while the built-in agent is used. Learn's example calls list_agent, which differs from the table name."),
        new("get_schema", WorkIqToolDecision.Deferred,
            "Returns schemas. Not needed in this slice. Learn says schemas can change, so pinning one needs a live tools/list capture first."),
        new("search_paths", WorkIqToolDecision.Deferred,
            "Searches API paths. Not needed in this slice. Any use needs a reviewed path policy first."),
    ];

    public static WorkIqToolDecision DecisionFor(string name)
    {
        foreach (var review in Reviewed)
        {
            if (string.Equals(review.Name, name, StringComparison.Ordinal))
            {
                return review.Decision;
            }
        }
        return WorkIqToolDecision.Unreviewed;
    }

    public static bool IsCallable(string name) =>
        DecisionFor(name) is WorkIqToolDecision.Allowed or WorkIqToolDecision.AllowedPreview;
}
