namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One row of the email log: everything recorded about the attempt, plus whether somebody
/// has since resent it. Personalisation values come back as the text that was stored.</summary>
public sealed record EmailLogEntryView
{
    public required Guid Id { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public required EmailLogSource Source { get; init; }
    public required string TemplateKey { get; init; }
    public required string Recipient { get; init; }
    public required string Subject { get; init; }
    public string? TemplateId { get; init; }
    public required IReadOnlyDictionary<string, string?> Personalisation { get; init; }
    public string? ClientReference { get; init; }

    /// <summary>The kind of the send this email came from (<see cref="NotificationSendKinds"/>), when its
    /// client reference is a send id and the send still exists.</summary>
    public string? SendKind { get; init; }
    public string? UnsubscribeUrl { get; init; }
    public required EmailLogOutcome Outcome { get; init; }
    public string? OutcomeDetail { get; init; }
    public string? NotifyMessageId { get; init; }
    public DateTime? ResentAtUtc { get; init; }
    public string? ResentBy { get; init; }

    /// <summary>Who caused the send, as stored: the admin's sign-in name or id. Null for an email
    /// the service sent on its own. Mask it with <see cref="RecipientMask.MaskIdentity"/> to show it.</summary>
    public string? SentBy { get; init; }

    /// <summary>What Notify reported for the message: a status from <see cref="NotifyDeliveryStatus"/>.
    /// Null until it is known.</summary>
    public string? DeliveryStatus { get; init; }

    /// <summary>Set on the row a resend wrote: the entry that was resent. Null for a first send, and
    /// for a resend whose original has since been deleted.</summary>
    public Guid? ResendOfId { get; init; }

    /// <summary>The row id of the confirm token that a confirmation email carried. A resend renews
    /// that sign-up and no other. Null for any other email.</summary>
    public Guid? ConfirmTokenId { get; init; }

    /// <summary>Any entry is offered for resend, whether or not it went the first time. The resend
    /// itself decides: whether the log holds enough to rebuild it, the suppression, follow and rate
    /// limit checks, and the cooldown after the last resend.</summary>
    public bool CanBeResent => true;
}
