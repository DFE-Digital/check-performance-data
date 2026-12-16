namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// One attempt to send an email, as a sender reports it. <paramref name="Personalisation"/> is
/// exactly what was (or would have been) handed to Notify, so a resend can rebuild the same email.
/// <paramref name="OutcomeDetail"/> is the reason a row was not sent, or the error a failed one got
/// back; it must never carry an API key. <paramref name="SentBy"/> is who caused the send; when it is
/// null the log uses <see cref="EmailLogSentByScope.Current"/>, and an email nobody asked for
/// (a list confirmation, a journey email) stays null.
/// </summary>
public sealed record EmailLogRecord(
    EmailLogSource Source,
    string TemplateKey,
    string Recipient,
    string Subject,
    string? TemplateId,
    IReadOnlyDictionary<string, object?> Personalisation,
    string? ClientReference,
    string? UnsubscribeUrl,
    EmailLogOutcome Outcome,
    string? OutcomeDetail,
    string? NotifyMessageId,
    string? SentBy = null);
