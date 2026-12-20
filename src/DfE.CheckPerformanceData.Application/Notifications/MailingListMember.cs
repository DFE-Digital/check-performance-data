namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One row of a membership listing or an export.</summary>
public sealed record MailingListMember
{
    public Guid SubscriberId { get; init; }
    public required string Email { get; init; }

    /// <summary>The name given when joining THIS list, if any. Not the sign-in name.</summary>
    public string? FirstName { get; init; }
    public string? LastName { get; init; }

    public string? DisplayName { get; init; }
    public string? OrganisationName { get; init; }
    public string? Ukprn { get; init; }
    public string? OrganisationUrn { get; init; }
    public string? Laestab { get; init; }
    public string? OrganisationTypeId { get; init; }
    public required DateTime JoinedAtUtc { get; init; }
    public DateTime? LastSeenAtUtc { get; init; }
    public required bool Confirmed { get; init; }
    public required bool Suppressed { get; init; }

    /// <summary>The page the person joined from, as a path with a leading slash. Null when the
    /// join did not come from a page, or the page no longer exists at all.</summary>
    public string? SourcePagePath { get; init; }
}
