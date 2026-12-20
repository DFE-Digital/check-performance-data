namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The values of <c>NotificationSend.Kind</c>.</summary>
public static class NotificationSendKinds
{
    public const string PageChanged = "PageChanged";
    public const string ListWelcome = "ListWelcome";
    public const string DailyDigest = "DailyDigest";
    public const string WeeklyDigest = "WeeklyDigest";

    /// <summary>
    /// The <see cref="DigestCadence"/> that a summary kind serves: Daily for a daily summary and
    /// Weekly for a weekly one. Null for a kind that is not a summary.
    /// </summary>
    public static string? SummaryCadence(string kind) => kind switch
    {
        DailyDigest => DigestCadence.Daily,
        WeeklyDigest => DigestCadence.Weekly,
        _ => null
    };
}
