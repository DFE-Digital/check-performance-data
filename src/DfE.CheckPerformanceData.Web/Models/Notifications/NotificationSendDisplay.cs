using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// How a send and its recipient rows read on screen, shared by every screen that lists sends: the
/// words and the GOV.UK tag colour for each state, and plain English for each skip reason.
/// </summary>
public static class NotificationSendDisplay
{
    /// <summary>As <see cref="DeliveryText(NotificationSendCounts)"/>. After the retention purge,
    /// the counts read zero, so the line says that the recipient details were deleted.</summary>
    public static string DeliveryText(NotificationSendSummary send) =>
        send.RecipientsPurgedAtUtc is null ? DeliveryText(send.Counts) : "Recipient details deleted";

    /// <summary>One line that says how far the delivery of a send has got.</summary>
    public static string DeliveryText(NotificationSendCounts counts)
    {
        // Rows that were skipped or held for a summary mean the send has begun, even though no
        // email has been tried yet.
        if (counts.Delivery.Attempted == 0 && counts.Waiting + counts.InFlight == 0
            && counts.Skipped == 0 && counts.Held == 0) return "Not started";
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

    /// <summary>The kind of the send, then its template and version when it names one.</summary>
    public static string KindAndTemplate(NotificationSendSummary send) =>
        send.TemplateName is null
            ? KindLabel(send.Kind)
            : $"{KindLabel(send.Kind)} · {send.TemplateName} version {send.TemplateVersion}";

    /// <summary>
    /// What the send is about. A summary covers every page a person follows, and a welcome is about
    /// a mailing list. A page send shows its page, or says the page was deleted or is gone.
    /// </summary>
    public static NotificationSendTopic Topic(NotificationSendSummary send) => send.Kind switch
    {
        NotificationSendKinds.DailyDigest or NotificationSendKinds.WeeklyDigest => NotificationSendTopic.Summary,
        NotificationSendKinds.ListWelcome => NotificationSendTopic.MailingList,
        _ when send.PageDeleted => NotificationSendTopic.DeletedPage,
        _ when send.PageNodeId is null || send.PageTitle is null => NotificationSendTopic.MissingPage,
        _ => NotificationSendTopic.Page
    };

    /// <summary>The name of the send's mailing list, or words that say the list is gone.</summary>
    public static string MailingListText(NotificationSendSummary send) =>
        send.MailingListName ?? "Mailing list no longer exists";

    public static string RecipientStateLabel(string status) => status switch
    {
        "Pending" => "Waiting",
        "Sending" => "Sending",
        "Sent" => "Sent",
        "Skipped" => "Not sent",
        "Failed" => "Failed",
        _ => status
    };

    public static string RecipientStateTag(string status) => status switch
    {
        "Pending" => "govuk-tag--grey",
        "Sending" => "govuk-tag--light-blue",
        "Sent" => "govuk-tag--green",
        "Skipped" => "govuk-tag--yellow",
        "Failed" => "govuk-tag--red",
        _ => "govuk-tag--grey"
    };

    /// <summary>Plain English for a skip reason. Every literal the outbox actually writes must be
    /// covered. An unrecognised value shows the raw reason rather than nothing, so a future reason
    /// never goes out unexplained.</summary>
    public static string? SkipReasonText(string? reason) => reason switch
    {
        null => null,
        "SendCancelled" => "The send was stopped",
        "Suppressed" => "Emails to this address are turned off",
        "PageRemoved" => "The page was deleted before this was sent",
        "PageUnpublished" => "The page was unpublished before this was sent",
        "NoTemplate" => "No email template to send",
        "TemplateMissing" => "No email template to send",
        "DuplicateAddress" => "Another subscriber on this send has the same address",
        "Erased" => "The address was erased before this was sent",
        "Unsubscribed" => "The person stopped following the page before this was sent",
        "ListRemoved" => "The mailing list was deleted before this was sent",
        NotificationRecipientStates.HeldForDigest => "Goes in the person's daily or weekly summary",
        NotificationRecipientStates.RecentWelcome => "The person had a welcome to this list in the last 24 hours",
        "NothingToSend" => "Nothing was waiting for this summary email",
        NotificationRecipientStates.AddressChanged => "The person's email address changed after this summary was gathered",
        _ => reason
    };

    /// <summary>Plain English for a skip reason, in words that fit the kind of send.</summary>
    public static string? SkipReasonText(string? reason, string? sendKind) => (reason, sendKind) switch
    {
        ("Unsubscribed", NotificationSendKinds.ListWelcome) => "The person left the mailing list before this was sent",
        _ => SkipReasonText(reason)
    };

    public static string ProgressLabel(NotificationSendProgress progress) => progress switch
    {
        NotificationSendProgress.Queued => "Queued",
        NotificationSendProgress.Sending => "Sending",
        NotificationSendProgress.Finished => "Finished",
        NotificationSendProgress.Stopped => "Stopped",
        _ => progress.ToString()
    };

    public static string ProgressTag(NotificationSendProgress progress) => progress switch
    {
        NotificationSendProgress.Queued => "govuk-tag--grey",
        NotificationSendProgress.Sending => "govuk-tag--light-blue",
        NotificationSendProgress.Finished => "govuk-tag--green",
        NotificationSendProgress.Stopped => "govuk-tag--orange",
        _ => "govuk-tag--grey"
    };
}
