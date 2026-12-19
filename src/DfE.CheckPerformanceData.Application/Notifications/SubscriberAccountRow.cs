namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One subscriber row on the person page — a DfE Sign-in account, an anonymous sign-up,
/// or a bare row kept only to block re-subscription.</summary>
public sealed record SubscriberAccountRow(
    Guid Id,
    bool SignedIn,
    bool Blocked,
    DateTime? ConfirmedAtUtc,
    DateTime CreatedAtUtc,
    DateTime? LastSeenAtUtc,
    string? DisplayName,
    string? OrganisationName,
    string? Ukprn,
    string? OrganisationUrn,
    string? OrganisationLaestab,
    string? OrganisationTypeId);
