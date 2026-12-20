namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A list with its membership counts, for the admin index.</summary>
public sealed record MailingListSummary
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>Whether joining this list asks for a first and last name.</summary>
    public NameCollection NameCollection { get; init; } = NameCollection.None;

    /// <summary>Members who can actually be emailed — confirmed and not suppressed.</summary>
    public required int ActiveMembers { get; init; }

    /// <summary>Members whose address has never been confirmed, so nothing may email them.</summary>
    public required int UnconfirmedMembers { get; init; }

    /// <summary>Every row on the list, whatever its status. The figure a member count must equal.</summary>
    public required int TotalMembers { get; init; }

    public required int JoinedLast7Days { get; init; }
    public required int JoinedLast30Days { get; init; }
    public required DateTime CreatedAtUtc { get; init; }

    /// <summary>The row version read in the same query as the rest, so a form built from this summary
    /// carries the version of the values it shows.</summary>
    public uint Version { get; init; }
}
