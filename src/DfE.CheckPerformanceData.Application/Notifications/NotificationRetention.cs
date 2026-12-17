namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The least values of the notification retention settings. The settings page refuses a smaller
/// value, and the purge jobs delete nothing when they read one from configuration.
/// </summary>
public static class NotificationRetention
{
    /// <summary>
    /// The delivery status check needs the recipient rows for up to eight days after a send, and
    /// "Retry failed emails" needs the failed rows.
    /// </summary>
    public const int SendRecipientLeastDays = 30;

    /// <summary>
    /// The send headers and subscription events stay longer than the widest range of the
    /// statistics page (<see cref="Statistics.NotificationStatsWindow.MaxCustomSpanDays"/>), so
    /// that page never shows a period whose data is deleted.
    /// </summary>
    public const int HistoryLeastDays = 400;

    /// <summary>A cutoff of now or later would empty the whole email log.</summary>
    public const int EmailLogLeastDays = 1;
}
