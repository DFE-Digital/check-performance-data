namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One address found by a search — every subscriber row sharing it, collapsed into one
/// line. <see cref="FirstId"/> is the lowest id sharing the address, used to link to the person
/// page (any row with that address routes to the same read). <see cref="Organisations"/> holds the
/// DfE Sign-in organisation names on those rows.</summary>
public sealed record SubscriberSearchRow(
    Guid FirstId,
    string Email,
    IReadOnlyList<string> Names,
    int ListCount,
    int PageCount,
    SubscriberStatus Status,
    string? SuppressionReason,
    IReadOnlyList<string> Organisations);
