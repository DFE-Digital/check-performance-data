namespace DfE.CheckPerformanceData.Persistence.Entities;

// "Email me when this page changes." One row per subscriber per page.
//
// Deliberately no navigation to PageNode. PageNode carries a soft-delete query filter, so a
// required reference would make every subscription of a deleted page vanish from EF's view while
// the row still existed — and an editor deleting a page must not silently destroy the record that
// people were following it. The page id is a plain column with a restricting foreign key.
public sealed class PageSubscription
{
    public Guid Id { get; set; }

    public Guid SubscriberId { get; set; }
    public Subscriber Subscriber { get; set; } = null!;

    public Guid PageNodeId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
