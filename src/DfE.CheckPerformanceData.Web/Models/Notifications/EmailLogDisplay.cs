using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>How a row of the log reads on screen.</summary>
public static class EmailLogDisplay
{
    /// <summary>Who caused the send, for display. An address is masked the way the send history
    /// masks it; no sender means the service sent it on its own.</summary>
    public static string SentByLabel(string? sentBy) =>
        string.IsNullOrWhiteSpace(sentBy) ? "Service (automatic)" : RecipientMask.MaskIdentity(sentBy)!;

    /// <summary>Whether the email reached the inbox, as far as GOV.UK Notify has told us. An email
    /// that did not go out has no delivery to report; one that did reads "Waiting" until the worker
    /// has looked it up.</summary>
    public static string DeliveryLabel(EmailLogOutcome outcome, string? deliveryStatus)
    {
        if (outcome != EmailLogOutcome.Sent) return "Not sent";
        if (string.IsNullOrEmpty(deliveryStatus)) return "Waiting";

        return deliveryStatus switch
        {
            NotifyDeliveryStatus.Delivered => "Delivered",
            NotifyDeliveryStatus.PermanentFailure => "Failed: address does not exist",
            NotifyDeliveryStatus.TemporaryFailure => "Failed: inbox not accepting",
            NotifyDeliveryStatus.TechnicalFailure => "Failed: technical problem",
            _ => "Unknown"
        };
    }

    public static string StatusLabel(EmailLogOutcome outcome) => outcome switch
    {
        EmailLogOutcome.Sent => "Sent",
        EmailLogOutcome.NotSent => "Not sent",
        _ => "Failed"
    };

    public static string StatusTagModifier(EmailLogOutcome outcome) => outcome switch
    {
        EmailLogOutcome.Sent => "govuk-tag--green",
        EmailLogOutcome.NotSent => "govuk-tag--grey",
        _ => "govuk-tag--red"
    };

    public static string SourceLabel(EmailLogSource source) => source switch
    {
        EmailLogSource.Journey => "Journey email",
        _ => "Notifications email"
    };

    /// <summary>What the email is, in words. A published template is sent as "Generic", so its
    /// client reference says more: a fixed word for a list confirmation or a test, a send id for a
    /// page-change email. Journey keys are type names, so they are split at their capitals;
    /// anything unrecognised is shown as it is stored.</summary>
    public static string TemplateLabel(string templateKey, string? clientReference = null, string? sendKind = null)
    {
        if (templateKey == "Generic")
        {
            var byReference = clientReference switch
            {
                "list-signup-confirmation" => "Mailing list confirmation",
                "page-follow-confirmation" => "Page follow confirmation",
                "page-follow-welcome" => "Page follow welcome",
                "admin-test-email" => "Test email",
                "template-test-send" => "Template test",
                "page-change-preview" => "Preview",
                _ => SendIdOf(clientReference) is null ? null : SendKindLabel(sendKind)
            };
            if (byReference is not null) return byReference;
        }

        return templateKey switch
        {
            "Generic" => "Email template",
            "ListSignupConfirmation" => "Mailing list confirmation",
            "PageFollowConfirmation" => "Page follow confirmation",
            "DlqThreshold" => "Dead letter queue alert",
            _ => SplitWords(templateKey)
        };
    }

    // What an outbox email is, from the kind of its send. A send of an unknown kind, or one that is
    // gone, is shown as a page change, which is what most sends are.
    private static string SendKindLabel(string? sendKind) => sendKind switch
    {
        NotificationSendKinds.ListWelcome => "Mailing list welcome",
        NotificationSendKinds.DailyDigest => "Daily summary",
        NotificationSendKinds.WeeklyDigest => "Weekly summary",
        _ => "Page change"
    };

    /// <summary>The send a page-change email belongs to: its client reference is the send id.
    /// Null for any other reference.</summary>
    public static Guid? SendIdOf(string? clientReference) =>
        Guid.TryParse(clientReference, out var id) && id != Guid.Empty ? id : null;

    private static string SplitWords(string key)
    {
        if (string.IsNullOrEmpty(key)) return key;
        var builder = new System.Text.StringBuilder(key.Length + 8);
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(key[i - 1]))
            {
                builder.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }

    /// <summary>A generic email's subject and body are shown as the email itself, so they are
    /// left out of the personalisation list on its page.</summary>
    public static bool IsGeneric(EmailLogEntryView entry) => entry.TemplateKey == "Generic";
}
