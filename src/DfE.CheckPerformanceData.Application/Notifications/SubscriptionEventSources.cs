namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The values <c>subscription_events.source</c> can hold, and which of them count as somebody
/// leaving for statistics purposes.
/// </summary>
public static class SubscriptionEventSources
{
    /// <summary>A person's own action — joining, leaving, or being suppressed by a bounce.</summary>
    public const string User = "user";

    /// <summary>An anonymous row folded into a signed-in one at sign-in. Not a leave: the person
    /// is still subscribed, just under a different row.</summary>
    public const string Merge = "merge";

    /// <summary>An address erased on request. Not a leave in the ordinary sense — the row is gone
    /// because it was deleted, not because anyone chose to stop hearing from the service — and
    /// excluding it keeps an erasure from ever showing up as a spike in unsubscribes.</summary>
    public const string Erasure = "erasure";

    /// <summary>A membership removed because an admin deleted its list. Not a leave: nobody chose
    /// to stop hearing from the service, and deleting a large list must not show as a spike in
    /// unsubscribes.</summary>
    public const string ListDeleted = "list-deleted";

    /// <summary>A row written by a data migration or backfill rather than a live action.</summary>
    public const string Backfill = "backfill";

    /// <summary>A follower removed by an admin from the Pages screen or the editor's Subscribers tab.
    /// Counts as a leave: somebody stopped getting the emails.</summary>
    public const string Admin = "admin";

    /// <summary>
    /// The SQL fragment, without a column name, that every statistics query filters a "Removed"
    /// event by. Written as <c>{alias}.{ExcludedFromLeavesSql}</c> or bare <c>{ExcludedFromLeavesSql}</c>
    /// depending on whether the query aliases the table, so the same literal reads naturally either way.
    /// </summary>
    public const string ExcludedFromLeavesSql =
        "source NOT IN ('" + Merge + "', '" + Erasure + "', '" + ListDeleted + "')";
}
