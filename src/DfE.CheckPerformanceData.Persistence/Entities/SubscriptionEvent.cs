namespace DfE.CheckPerformanceData.Persistence.Entities;

// One subscription starting or ending. Written by database triggers on page_subscriptions and
// list_subscriptions, never by application code, so that every path that adds or removes a
// subscription is recorded — including bulk deletes and anything written later.
public sealed class SubscriptionEvent
{
    public long Id { get; set; }

    /// <summary>"Added" or "Removed".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>"Page" or "List".</summary>
    public string Target { get; set; } = string.Empty;

    // No navigation property and no foreign key on any of the three id columns below: a cascade
    // delete of a subscriber fires the subscription triggers, which insert an event referencing
    // the subscriber being deleted — a foreign key here would fail at statement end. Unlike
    // PageSubscription.PageNodeId (which keeps a restricting foreign key and only drops the
    // navigation, for the soft-delete query filter), these three columns carry no constraint at
    // all.
    public Guid? SubscriberId { get; set; }
    public Guid? PageNodeId { get; set; }
    public Guid? MailingListId { get; set; }

    /// <summary>"user", "merge", "erasure", "backfill" or "admin".</summary>
    public string Source { get; set; } = "user";

    public DateTime OccurredAtUtc { get; set; }
}
