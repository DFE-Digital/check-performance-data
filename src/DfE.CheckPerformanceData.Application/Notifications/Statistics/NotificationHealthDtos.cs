namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

/// <summary>Why a sign-up widget cannot reach a working list.</summary>
public enum MisconfiguredWidgetReason
{
    NoListKey,
    NoSuchList,
    ListClosed
}

public sealed record MisconfiguredWidget(
    Guid PageNodeId, string PageTitle, string PagePath, string ListKey, MisconfiguredWidgetReason Reason);

public sealed record TemplateDraftRow(string Key, string Name, int DraftVersion, int? LiveVersion);

public sealed record StuckSendRow(Guid SendId, string Subject, DateTime CreatedAtUtc, int Outstanding);

/// <summary>A template with nothing in use right now, or whose live version is about to end with
/// nothing scheduled to follow it.</summary>
public sealed record TemplateGapRow(
    string Key, string Name, bool IsRequired, int? LiveVersion, DateTime? LiveEndsUtc,
    int? NextScheduledVersion, DateTime? NextScheduledFromUtc);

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
    bool SendingHeld);

public interface INotificationHealthService
{
    Task<NotificationHealthReport> GetReportAsync(CancellationToken ct = default);
}
