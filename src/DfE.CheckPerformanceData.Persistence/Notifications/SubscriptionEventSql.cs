using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>SQL text about <c>subscription_events</c> that the statistics queries share.</summary>
public static class SubscriptionEventSql
{
    /// <summary>
    /// The SQL fragment, without a table alias, that every statistics query filters a "Removed"
    /// event by: the sources in <see cref="SubscriptionEventSources"/> that are not somebody leaving.
    /// Written as <c>{alias}.{ExcludedFromLeaves}</c> or bare <c>{ExcludedFromLeaves}</c>, so the
    /// same literal reads naturally either way.
    /// </summary>
    public const string ExcludedFromLeaves =
        "source NOT IN ('" + SubscriptionEventSources.Merge + "', '" + SubscriptionEventSources.Erasure + "', '"
        + SubscriptionEventSources.ListDeleted + "')";
}
