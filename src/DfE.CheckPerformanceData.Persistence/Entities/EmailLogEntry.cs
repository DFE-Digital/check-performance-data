namespace DfE.CheckPerformanceData.Persistence.Entities;

// One attempt to send one email, by any route, and what came of it.
//
// Written whether or not the email went: the point of the log is to show what did NOT go and why,
// so it can be resent once the cause is fixed. Holds the recipient's address and the full
// personalisation, so it is purged on a retention schedule and on a subscriber's erasure request.
public sealed class EmailLogEntry
{
    public Guid Id { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>"Module" or "Journey".</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Which email this was: "Generic", "ListSignupConfirmation", a journey notification
    /// type, or "DlqThreshold". A resend uses it to pick the template that is current now.</summary>
    public string TemplateKey { get; set; } = string.Empty;

    /// <summary>Trimmed and lower-cased, so erasure can find every row for an address.</summary>
    public string Recipient { get; set; } = string.Empty;

    /// <summary>The rendered subject for a generic email; a readable label for the others.</summary>
    public string Subject { get; set; } = string.Empty;

    public string? TemplateId { get; set; }

    /// <summary>The values handed to Notify, as a JSON object.</summary>
    public string PersonalisationJson { get; set; } = "{}";

    public string? ClientReference { get; set; }
    public string? UnsubscribeUrl { get; set; }

    /// <summary>"Sent", "NotSent" or "Failed".</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>Why it was not sent, or the error a failed attempt got back.</summary>
    public string? OutcomeDetail { get; set; }

    public string? NotifyMessageId { get; set; }

    /// <summary>Set when somebody resends this email. The resend writes a row of its own.</summary>
    public DateTime? ResentAtUtc { get; set; }
    public string? ResentBy { get; set; }

    /// <summary>Who caused the send: the admin's sign-in name or id, or whoever started the
    /// page-change send. Null for an email the service sent on its own.</summary>
    public string? SentBy { get; set; }

    /// <summary>What GOV.UK Notify reported once the message resolved: a terminal Notify status,
    /// or "unknown-after-retention". Null while the outcome is not known yet.</summary>
    public string? DeliveryStatus { get; set; }
    public DateTime? DeliveryStatusAtUtc { get; set; }

    /// <summary>Set on the row a resend wrote: the entry it was a resend of. Cleared if that entry
    /// is deleted.</summary>
    public Guid? ResendOfId { get; set; }

    /// <summary>The row id of the confirm token that a confirmation email carried, never the token
    /// itself. A resend renews that exact sign-up. Null for any other email, and when the token row
    /// could not be found at the time.</summary>
    public Guid? ConfirmTokenId { get; set; }
}
