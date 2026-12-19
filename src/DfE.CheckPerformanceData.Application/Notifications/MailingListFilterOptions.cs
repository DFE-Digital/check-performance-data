namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The organisation-type and local-authority values actually present among a list's
/// members, for populating the two segment filters as selects rather than free text.</summary>
public sealed record MailingListFilterOptions
{
    public required IReadOnlyList<string> OrganisationTypeIds { get; init; }
    public required IReadOnlyList<string> LocalAuthorities { get; init; }
}
