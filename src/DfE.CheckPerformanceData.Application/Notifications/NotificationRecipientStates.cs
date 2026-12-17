namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The one place the send history and its drill-in turn a recipient row's raw status and skip
/// reason into words an admin reads, so the two screens can never say something different about
/// the same row.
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

    public static string StateLabel(string status) => status switch
    {
        "Pending" => "Waiting",
        "Sending" => "Sending",
        "Sent" => "Sent",
        "Skipped" => "Not sent",
        "Failed" => "Failed",
        _ => status
    };

    public static string StateTag(string status) => status switch
    {
        "Pending" => "govuk-tag--grey",
        "Sending" => "govuk-tag--light-blue",
        "Sent" => "govuk-tag--green",
        "Skipped" => "govuk-tag--yellow",
        "Failed" => "govuk-tag--red",
        _ => "govuk-tag--grey"
    };

    /// <summary>Plain English for a skip reason. Every literal the outbox actually writes must be
    /// covered — an unrecognised value falls back to showing the raw reason rather than nothing,
    /// which is what would let a future reason go out unexplained.</summary>
    public static string? SkipReasonText(string? reason) => reason switch
    {
        null => null,
        "SendCancelled" => "The send was stopped",
        "Suppressed" => "Emails to this address are turned off",
        "PageRemoved" => "The page was deleted before this was sent",
        "NoTemplate" => "No email template to send",
        "TemplateMissing" => "No email template to send",
        "DuplicateAddress" => "Another subscriber on this send has the same address",
        "Erased" => "The address was erased before this was sent",
        "Unsubscribed" => "The person stopped following the page before this was sent",
        "ListRemoved" => "The mailing list was deleted before this was sent",
        HeldForDigest => "Goes in the person's daily or weekly summary",
        RecentWelcome => "The person had a welcome to this list in the last 24 hours",
        "NothingToSend" => "Nothing was waiting for this summary email",
        AddressChanged => "The person's email address changed after this summary was gathered",
        _ => reason
    };

    /// <summary>Plain English for a skip reason, in words that fit the kind of send.</summary>
    public static string? SkipReasonText(string? reason, string? sendKind) => (reason, sendKind) switch
    {
        ("Unsubscribed", NotificationSendKinds.ListWelcome) => "The person left the mailing list before this was sent",
        _ => SkipReasonText(reason)
    };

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
