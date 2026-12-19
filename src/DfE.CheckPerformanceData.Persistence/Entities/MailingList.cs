using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Entities;

// A named list people can join from a subscribe widget. The service collects and exports the
// membership; the emails themselves are sent from elsewhere, so there is deliberately nothing here
// about templates or sends.
public sealed class MailingList
{
    public Guid Id { get; set; }

    // The stable identifier an editor puts in a widget's listKey prop. Unique, lower-cased,
    // hyphenated. Renaming the display Name must never break a page, which is why the widget stores
    // this and not the name.
    public string Key { get; set; } = string.Empty;

    // What a visitor sees on the subscribe control and on their preferences page.
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    // A closed list keeps its members and stays exportable but accepts no new joins, and a widget
    // pointing at it renders nothing. Closing is what you want when a campaign ends; deleting a
    // list would destroy the record of who asked to be on it. Deleting only hides the list (see
    // DeletedAtUtc).
    public bool IsActive { get; set; } = true;

    // Whether joining this list asks for a first and last name. Stored as the name (see the
    // column's HasConversion<string>()) so a new setting does not renumber existing rows, matching
    // the RulesConfigType convention. Changing it only affects sign-ups from this point on; names
    // already given are not touched.
    public NameCollection NameCollection { get; set; } = NameCollection.None;

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }

    // Set when an admin deletes the list. The row and its memberships stay for the record, but a
    // query filter hides the list from every page and flow, and the key stays taken. Mirrors the
    // PageNode.DeletedDate precedent.
    public DateTime? DeletedAtUtc { get; set; }

    public string? DeletedBy { get; set; }

    public ICollection<ListSubscription> Subscriptions { get; set; } = [];
}
