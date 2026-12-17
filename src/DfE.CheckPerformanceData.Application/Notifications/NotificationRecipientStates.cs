namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The skip reasons a recipient row can carry, and the state filter of the send drill-in. The words
/// and tag colours an admin sees are in the Web project (<c>NotificationSendDisplay</c>).
/// </summary>
public static class NotificationRecipientStates
{
    /// <summary>The skip reason on a recipient row whose person gets the change in a daily or weekly
    /// summary email instead of an email of its own. It is not a failure.</summary>
    public const string HeldForDigest = "HeldForDigest";

    /// <summary>The skip reason on a list welcome that is not sent, because the same subscriber
    /// already had a welcome to the same list in the last 24 hours. It stops a join and leave loop
    /// from filling a mailbox.</summary>
    public const string RecentWelcome = "RecentWelcome";

    /// <summary>The skip reason on a daily or weekly summary row whose subscriber moved to another
    /// address after the summary was gathered. The summary was gathered for the old address, so it
    /// is not sent to either address.</summary>
    public const string AddressChanged = "AddressChanged";

    public static RecipientStateFilter ParseFilter(string? value) => value?.ToLowerInvariant() switch
    {
        "failed" => RecipientStateFilter.Failed,
        "not-sent" => RecipientStateFilter.NotSent,
        "waiting" => RecipientStateFilter.Waiting,
        "sent" => RecipientStateFilter.Sent,
        _ => RecipientStateFilter.All
    };

    public static string ToQueryValue(RecipientStateFilter filter) => filter switch
    {
        RecipientStateFilter.Failed => "failed",
        RecipientStateFilter.NotSent => "not-sent",
        RecipientStateFilter.Waiting => "waiting",
        RecipientStateFilter.Sent => "sent",
        _ => "all"
    };
}
