using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Reads the record of every email a page-change send has attempted: how far each got, what was
/// delivered, and what failed. The one place the index and the drill-in both read from, so they
/// cannot disagree about what happened to a send.
/// </summary>
public interface INotificationSendHistory
{
    /// <summary>Newest first. When <paramref name="pageNodeId"/> is set, only that page's sends are
    /// listed and counted.</summary>
    Task<NotificationSendPage> ListAsync(
        int page, int pageSize, Guid? pageNodeId = null, CancellationToken ct = default);

    /// <summary>Every page that has at least one send, deleted pages included, ordered by title.</summary>
    Task<IReadOnlyList<NotificationSendPageOption>> ListPagesWithSendsAsync(CancellationToken ct = default);

    Task<NotificationSendSummary?> GetAsync(Guid sendId, CancellationToken ct = default);

    Task<NotificationRecipientPage> GetRecipientsAsync(
        Guid sendId, RecipientStateFilter filter, int page, int pageSize, CancellationToken ct = default);
}
