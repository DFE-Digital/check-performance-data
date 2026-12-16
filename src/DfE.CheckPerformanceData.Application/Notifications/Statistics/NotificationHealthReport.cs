namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>
/// Everything the health panel needs, gathered in one read. Every item here is a failure mode that
/// is otherwise silent by design — a misconfigured widget renders nothing, an unpublished template
/// draft changes nothing until someone remembers to publish it — so this is the one place an
/// operator can see all of them at a glance.
/// </summary>
public sealed record NotificationHealthReport(
    IReadOnlyList<MisconfiguredWidget> Widgets,
    IReadOnlyList<TemplateDraftRow> TemplateDrafts,
    IReadOnlyList<TemplateGapRow> TemplateGaps,
    int Suppressed,
    int SharedAddressCount,
    IReadOnlyList<string> SharedAddressesMasked,
    int UnconfirmedSignups,
    DateTime? OldestUnconfirmedSignupUtc,
    IReadOnlyList<StuckSendRow> StuckSends,
    /// <summary>True while sending is off, or on with no usable key on a host that does not
    /// simulate — the outbox is holding rows rather than draining them.</summary>
    bool SendingHeld,
    /// <summary>When a pause after repeated GOV.UK Notify failures ends, while one is in force.
    /// Null when there is no pause, or it has ended. A pause ends by itself, unlike a hold.</summary>
    DateTime? OutboxPausedUntilUtc = null);
