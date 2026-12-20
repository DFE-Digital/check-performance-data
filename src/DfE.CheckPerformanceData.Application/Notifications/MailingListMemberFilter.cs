namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Narrows a membership listing or export. Screen and export share this type, and both
/// build their query the same way, so the two can never disagree about which rows a filter means.</summary>
public sealed record MailingListMemberFilter
{
    public MailingListMemberStatus Status { get; init; } = MailingListMemberStatus.Mailable;

    /// <summary>Case-insensitive match against organisation name or address.</summary>
    public string? Search { get; init; }

    /// <summary>Inclusive UTC day. Compared against when the row joined the list.</summary>
    public DateOnly? JoinedFrom { get; init; }

    /// <summary>Inclusive UTC day.</summary>
    public DateOnly? JoinedTo { get; init; }

    /// <summary>Exact match against the GIAS establishment type code.</summary>
    public string? OrganisationTypeId { get; init; }

    /// <summary>A 3-digit local-authority code, matched against the first three characters of the
    /// digits-only LAESTAB.</summary>
    public string? LocalAuthority { get; init; }

    /// <summary>Signed in within the last N days. A row with no recorded sign-in never matches.</summary>
    public int? SeenWithinDays { get; init; }
}
