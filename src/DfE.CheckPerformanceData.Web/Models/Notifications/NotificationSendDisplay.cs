using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>Plain-text labels for a send, shared by every screen that lists sends.</summary>
public static class NotificationSendDisplay
{
    /// <summary>One line that says how far the delivery of a send has got.</summary>
    /// <summary>As <see cref="DeliveryText(NotificationSendCounts)"/>. After the retention purge,
    /// the counts read zero, so the line says that the recipient details were deleted.</summary>
    public static string DeliveryText(NotificationSendSummary send) =>
        send.RecipientsPurgedAtUtc is null ? DeliveryText(send.Counts) : "Recipient details deleted";

    public static string DeliveryText(NotificationSendCounts counts)
    {
        if (counts.Delivery.Attempted == 0 && counts.Waiting + counts.InFlight == 0) return "Not started";
        var parts = new List<string>
        {
            $"{counts.Delivery.Delivered:N0} delivered",
            $"{counts.Delivery.Failed:N0} failed",
            $"{counts.Delivery.Unknown:N0} unknown"
        };
        var waiting = counts.Waiting + counts.InFlight;
        if (waiting > 0) parts.Add($"{waiting:N0} waiting");
        if (counts.Skipped > 0) parts.Add($"{counts.Skipped:N0} not sent");
        if (counts.Held > 0) parts.Add($"{counts.Held:N0} in a summary email");
        return string.Join(" · ", parts);
    }

    public static string KindLabel(string kind) => kind switch
    {
        NotificationSendKinds.PageChanged => "Page changed",
        NotificationSendKinds.ListWelcome => "List welcome",
        NotificationSendKinds.DailyDigest => "Daily summary",
        NotificationSendKinds.WeeklyDigest => "Weekly summary",
        _ => kind
    };
}
