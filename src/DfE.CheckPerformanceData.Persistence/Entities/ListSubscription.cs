namespace DfE.CheckPerformanceData.Persistence.Entities;

// Membership of a mailing list. One row per subscriber per list.
public sealed class ListSubscription
{
    public Guid Id { get; set; }

    public Guid SubscriberId { get; set; }
    public Subscriber Subscriber { get; set; } = null!;

    public Guid MailingListId { get; set; }
    public MailingList MailingList { get; set; } = null!;

    public DateTime CreatedAtUtc { get; set; }

    // Given for THIS list at THIS join — never subscriber-level (see SubscriberToken's pending
    // columns for the anonymous case). Null means not given, whether because the list does not ask
    // or the person skipped an optional field.
    public string? FirstName { get; set; }
    public string? LastName { get; set; }

    // The page the person joined from, when the join came from a page that offers the list. Null
    // for admin imports, older memberships and joins with no page. Not a foreign key and no
    // navigation: pages are soft-deleted behind a query filter, and the id must outlive the page.
    public Guid? SourcePageNodeId { get; set; }
}
