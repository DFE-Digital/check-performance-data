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

public sealed record TemplateDraftRow(string Key, string Name, int DraftVersion, int? PublishedVersion);

public sealed record StuckSendRow(Guid SendId, string Subject, DateTime CreatedAtUtc, int Outstanding);

/// <summary>
/// Everything the health panel needs, gathered in one read. Every item here is a failure mode that
/// is otherwise silent by design — a misconfigured widget renders nothing, an unpublished template
/// draft changes nothing until someone remembers to publish it — so this is the one place an
/// operator can see all of them at a glance.
/// </summary>
public sealed record NotificationHealthReport(
    IReadOnlyList<MisconfiguredWidget> Widgets,
    IReadOnlyList<TemplateDraftRow> TemplateDrafts,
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
