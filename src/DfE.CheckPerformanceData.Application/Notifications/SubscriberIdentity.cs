namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Who is subscribing, captured from the signed-in claims at the moment they ask. Passed in rather
/// than resolved inside the service because the organisation details are a snapshot of what was
/// true when they subscribed — the subscriber may later have no live login at all, and re-reading
/// them at send time would attribute them to an organisation they have since left.
/// </summary>
public sealed record SubscriberIdentity
{
    public required string UserSub { get; init; }
    public required string Email { get; init; }
    public string? DisplayName { get; init; }
    public string? OrganisationName { get; init; }
    public string? Ukprn { get; init; }
    public string? OrganisationUrn { get; init; }
    public string? OrganisationLaestab { get; init; }
    public string? OrganisationTypeId { get; init; }
}
