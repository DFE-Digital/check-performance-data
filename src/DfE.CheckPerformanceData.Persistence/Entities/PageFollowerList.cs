namespace DfE.CheckPerformanceData.Persistence.Entities;

// The name an admin gives to the people who follow one page. A page with no row here uses a
// default name ("Changes to <title>"), which is worked out when it is read and never stored.
//
// No navigation to PageNode, for the same reason as PageSubscription: PageNode has a soft-delete
// query filter, and a required reference would hide the row of a deleted page.
public sealed class PageFollowerList
{
    public Guid PageNodeId { get; set; }

    public string Name { get; set; } = string.Empty;

    // The name trimmed and in lower case. A unique index on it stops two pages taking one name.
    public string NameNormalised { get; set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; set; }

    public string? UpdatedBy { get; set; }
}
