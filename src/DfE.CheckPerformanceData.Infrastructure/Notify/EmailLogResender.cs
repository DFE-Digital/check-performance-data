using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Sends a row of the email log again through the sender that owns that kind of email, so the new
// attempt uses today's channel and template ids and is recorded by the same code that records a
// first send. Nothing here writes a log row itself: the senders do, and this only marks the
// original as resent once something has been attempted.
public sealed class EmailLogResender : IEmailLogResender
{
    // Who the original row says resent it when the caller could not say.
    private const string UnknownResender = "Unknown user";

    private readonly IEmailLog _log;
    private readonly INotificationMailer _mailer;
    private readonly INotifyService _journey;

    public EmailLogResender(IEmailLog log, INotificationMailer mailer, INotifyService journey)
    {
        _log = log;
        _mailer = mailer;
        _journey = journey;
    }

    public async Task<EmailLogResendResult> ResendAsync(Guid id, string? resentBy, CancellationToken ct = default)
    {
        var entry = await _log.GetAsync(id, ct);
        if (entry is null)
        {
            return new EmailLogResendResult(EmailLogResendStatus.NotFound, "There is no such email in the log.");
        }

        if (!entry.CanBeResent)
        {
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable,
                entry.Outcome == EmailLogOutcome.Sent
                    ? "This email was sent, so there is nothing to resend."
                    : "This email has already been resent. Resend the newer entry instead.");
        }

        var attempt = await AttemptAsync(entry, ct);
        if (attempt is null)
        {
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable,
                "The log does not hold enough of this email to send it again.");
        }

        // Whatever the outcome, the original is done with: the new attempt has its own row, and
        // that is the one to resend if this one did not go either. Not cancellable, because an
        // email that has been attempted must not leave its original still offering a resend.
        await _log.MarkResentAsync(id, string.IsNullOrWhiteSpace(resentBy) ? UnknownResender : resentBy,
            CancellationToken.None);

        return EmailLogResendResult.From(attempt);
    }

    // Null when the row cannot be rebuilt into an email, in which case nothing was attempted.
    private async Task<EmailResendResult?> AttemptAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (entry.Source == EmailLogSource.Journey)
        {
            return await _journey.ResendAsync(entry.Recipient, entry.TemplateKey, entry.Personalisation, ct);
        }

        switch (entry.TemplateKey)
        {
            case NotificationMailer.GenericTemplateKey:
                if (entry.Personalisation.GetValueOrDefault("body") is not { } body)
                {
                    return null;
                }

                var subject = entry.Personalisation.GetValueOrDefault("subject") ?? entry.Subject;
                var outcome = await _mailer.SendRenderedAsync(
                    entry.Recipient, subject, body, entry.UnsubscribeUrl, entry.ClientReference, ct);
                return FromMailer(outcome);

            case NotificationMailer.ListSignupConfirmationTemplateKey:
                return await _mailer.ResendListConfirmationAsync(entry.Recipient, entry.Personalisation, ct);

            default:
                return null;
        }
    }

    // A mocked send "succeeds" without anything leaving, so it is not sent, with the reason.
    private static EmailResendResult FromMailer(NotifySendOutcome outcome)
    {
        if (!outcome.Succeeded)
        {
            return new EmailResendResult(
                EmailLogOutcome.Failed,
                outcome.Error is null ? null : EmailLogRecording.DescribeNotifyError(outcome.Error));
        }

        if (outcome.Mocked)
        {
            return new EmailResendResult(
                EmailLogOutcome.NotSent,
                outcome.MockReason is { } reason
                    ? NotifyMockReasonSentence.For(reason)
                    : "GOV.UK Notify is not set up to send emails.");
        }

        return new EmailResendResult(EmailLogOutcome.Sent, null, outcome.MessageId);
    }
}
