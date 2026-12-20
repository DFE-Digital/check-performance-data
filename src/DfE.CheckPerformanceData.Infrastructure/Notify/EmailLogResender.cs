using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Sends a row of the email log again through the sender that owns that kind of email, so the new
// attempt uses today's channel and template ids and is recorded by the same code that records a
// first send. Nothing here writes a log row itself: the senders do. Before anything is sent, the
// guard checks suppression, that the person still wants the email (the page follow, the list
// membership or the summary frequency) and the rate limits, and the original row is claimed, so a
// double click sends one email.
public sealed class EmailLogResender(
    IEmailLog log, INotificationMailer mailer, INotifyService journey, IEmailResendGuard guard,
    IEmailLinkRenewer links, ILogger<EmailLogResender>? logger = null) : IEmailLogResender
{
    // Who the original row says resent it when the caller could not say.
    private const string UnknownResender = "Unknown user";

    private const string CannotRebuildRefusal = "The log does not hold enough of this email to send it again.";

    private readonly ILogger _logger = logger ?? NullLogger<EmailLogResender>.Instance;

    public async Task<EmailLogResendResult> ResendAsync(Guid id, string? resentBy, CancellationToken ct = default)
    {
        var entry = await log.GetAsync(id, ct);
        if (entry is null)
        {
            return new EmailLogResendResult(EmailLogResendStatus.NotFound, "There is no such email in the log.");
        }

        if (entry.Source == EmailLogSource.Journey && NotifyService.LogCannotRebuild(entry.TemplateKey))
        {
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable,
                "This email listed pupil names, which the email log does not keep, so it cannot be sent again.");
        }

        if (!CanRebuild(entry))
        {
            return new EmailLogResendResult(EmailLogResendStatus.NotResendable, CannotRebuildRefusal);
        }

        // The log keeps no live token. Checked before the guard, so a row that cannot get fresh
        // links spends none of the admin's allowance.
        if (await links.RefuseAsync(entry, ct) is { } linkRefusal)
        {
            return new EmailLogResendResult(EmailLogResendStatus.NotResendable, linkRefusal);
        }

        // Claimed before the guard, so a second click finds the row taken and spends none of the
        // admin's allowance. The row can be resent again once IEmailLog.ResendCooldown has passed.
        var claimedBy = string.IsNullOrWhiteSpace(resentBy) ? UnknownResender : resentBy;
        if (await log.TryClaimResendAsync(id, claimedBy, ct) is not { } claimedAt)
        {
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable,
                "This email was resent a moment ago, so it was not sent again.");
        }

        // A refusal sends nothing and spends no allowance, so it gives the claim back and no cooldown
        // sticks. An exception here (or a cancelled request) sent nothing either, so the claim goes
        // back then too, whatever the caller's token says.
        string? refusal;
        EmailLogEntryView? renewed;
        try
        {
            refusal = await guard.RefuseAsync(entry, ct);
            if (refusal is not null)
            {
                await ReleaseAsync(entry, claimedBy, claimedAt, CancellationToken.None);
                return new EmailLogResendResult(EmailLogResendStatus.NotResendable, refusal);
            }

            // Minted after the claim, so a double click makes no spare tokens.
            renewed = await links.RenewAsync(entry, ct);
        }
        catch (Exception ex)
        {
            await NothingSentAsync(entry, null, claimedBy, claimedAt);
            if (ex is OperationCanceledException) throw;

            _logger.LogWarning(
                "A resend from the email log could not be prepared, so nothing was sent. {ExceptionType}",
                ex.GetType().Name);
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable, "This email could not be sent. Nothing was sent. Try again later.");
        }

        // The last check stops a masked link going out whatever the renewer returned.
        if (renewed is null || HoldsMaskedLink(renewed))
        {
            // A renewer that left one link masked may have made the others, and no email holds them.
            await NothingSentAsync(entry, renewed, claimedBy, claimedAt);
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable,
                "The links in this email could not be made again, so it was not sent.");
        }

        // The senders write the new row, so the scope is how it learns which entry it repeats.
        EmailResendResult? attempt;
        try
        {
            using (EmailLogResendScope.Begin(id))
            using (EmailLogSentByScope.Begin(resentBy))
            {
                attempt = await AttemptAsync(renewed, ct);
            }
        }
        catch (Exception ex)
        {
            // The senders catch a failure of the Notify call itself and return its outcome. So an
            // exception that reaches here came before anything was sent: the template, the channel or
            // the database. The fresh links are revoked and the claim is given back, so no live
            // token waits in an email that never went and no cooldown sticks.
            await NothingSentAsync(entry, renewed, claimedBy, claimedAt);
            if (ex is OperationCanceledException) throw;

            _logger.LogWarning(
                "A resend from the email log could not be prepared, so nothing was sent. {ExceptionType}",
                ex.GetType().Name);
            return new EmailLogResendResult(
                EmailLogResendStatus.NotResendable, "This email could not be sent. Nothing was sent. Try again later.");
        }

        // CanRebuild passed for the stored row, but the renewed row is what is sent. When no sender
        // can rebuild it, nothing was sent: the fresh links are revoked and the claim is given back.
        if (attempt is null)
        {
            await NothingSentAsync(entry, renewed, claimedBy, claimedAt);
            return new EmailLogResendResult(EmailLogResendStatus.NotResendable, CannotRebuildRefusal);
        }

        // The allowance limits real mail. A mocked send (sending off, or a fake channel) sends
        // nothing, so the allowance comes back. The claim stays: the attempt has a log row of its
        // own, and the original row says it was resent and links to it. A send that reached GOV.UK
        // Notify keeps the allowance, whether it went or failed.
        if (attempt.Outcome == EmailLogOutcome.NotSent)
        {
            await TryCleanUpAsync("give back the test-send allowance", () => guard.GiveBackAsync(entry));
        }

        // The outcome is known now, so it is recorded whatever the caller's token says. A failure
        // here must not turn an email that went into an error for the admin. Each record has its own
        // try: one that fails must not stop the other, or "Retry failed" could send the email again.
        // A confirm link that went is kept by a repeat sign-up request; one that did not is
        // replaced.
        await TryRecordAsync(entry, () => links.RecordResendOutcomeAsync(renewed, attempt.Outcome, CancellationToken.None));

        // An email that went takes over a failed row of the send it came from, so "Retry failed"
        // does not deliver it a second time. One that failed but may have reached Notify marks that
        // row, so "Retry failed" asks Notify first.
        if (attempt.Outcome == EmailLogOutcome.Sent && attempt.NotifyMessageId is { } messageId)
        {
            await TryRecordAsync(entry, async () =>
            {
                // False means no Failed row took the email over (the reference is not a send id, or
                // the row is not Failed any more). Said in the log, so a later duplicate can be traced.
                if (!await guard.RecordResentAsync(entry, messageId, CancellationToken.None))
                {
                    if (Guid.TryParse(entry.ClientReference, out var sendId))
                    {
                        _logger.LogWarning(
                            "Email log entry {EntryId} was resent, but no failed row of send {SendId} took it over",
                            entry.Id, sendId);
                    }
                    else
                    {
                        _logger.LogDebug("Email log entry {EntryId} was resent and belongs to no send", entry.Id);
                    }
                }
            });
        }
        else if (attempt.Outcome == EmailLogOutcome.Failed && attempt.MayHaveGone)
        {
            await TryRecordAsync(entry, () => guard.RecordMayHaveGoneAsync(entry, CancellationToken.None));
        }

        return EmailLogResendResult.From(attempt);
    }

    // The send an entry came from, for the log: its client reference when that is a send id.
    private static string SendIdOf(EmailLogEntryView entry) =>
        Guid.TryParse(entry.ClientReference, out var sendId) ? sendId.ToString() : "none";

    private async Task TryRecordAsync(EmailLogEntryView entry, Func<Task> record)
    {
        try
        {
            await record();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Email log entry {EntryId} (send {SendId}) was resent, but its outcome could not be recorded: {ExceptionType}",
                entry.Id, SendIdOf(entry), ex.GetType().Name);
        }
    }

    private Task ReleaseAsync(EmailLogEntryView entry, string claimedBy, DateTime claimedAt, CancellationToken ct) =>
        log.ReleaseResendClaimAsync(entry.Id, claimedBy, claimedAt, entry.ResentAtUtc, entry.ResentBy, ct);

    // After the guard passed, nothing was sent: the fresh links are revoked, the claim is given back
    // and so is the test-send allowance. Each step runs on its own, whatever the caller's token says.
    // The likely cause of a failure is the database, so one step failing must not skip the others.
    private async Task NothingSentAsync(
        EmailLogEntryView entry, EmailLogEntryView? renewed, string claimedBy, DateTime claimedAt)
    {
        if (renewed is not null)
        {
            await TryCleanUpAsync("revoke the fresh links", () => links.RevokeUnsentAsync(entry, renewed, CancellationToken.None));
        }

        await TryCleanUpAsync("give back the resend claim", () => ReleaseAsync(entry, claimedBy, claimedAt, CancellationToken.None));
        await TryCleanUpAsync("give back the test-send allowance", () => guard.GiveBackAsync(entry));
    }

    private async Task TryCleanUpAsync(string step, Func<Task> cleanUp)
    {
        try
        {
            await cleanUp();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "A resend from the email log sent nothing, and could not {Step}. {ExceptionType}", step, ex.GetType().Name);
        }
    }

    private static bool HoldsMaskedLink(EmailLogEntryView entry) =>
        EmailLinkRedaction.HoldsMaskedLink(entry.Subject)
        || EmailLinkRedaction.HoldsMaskedLink(entry.UnsubscribeUrl)
        || entry.Personalisation.Values.Any(EmailLinkRedaction.HoldsMaskedLink);

    // The same decision AttemptAsync takes, without sending: true when the row holds enough to
    // rebuild the email.
    private static bool CanRebuild(EmailLogEntryView entry) =>
        entry.Source == EmailLogSource.Journey || entry.TemplateKey switch
        {
            NotificationMailer.GenericTemplateKey => entry.Personalisation.GetValueOrDefault("body") is not null,
            NotificationMailer.ListSignupConfirmationTemplateKey => true,
            NotificationMailer.PageFollowConfirmationTemplateKey => true,
            NotificationMailer.PageFollowWelcomeTemplateKey => true,
            _ => false
        };

    // Null when the row cannot be rebuilt into an email, in which case nothing was attempted.
    private async Task<EmailResendResult?> AttemptAsync(EmailLogEntryView entry, CancellationToken ct)
    {
        if (entry.Source == EmailLogSource.Journey)
        {
            return await journey.ResendAsync(entry.Recipient, entry.TemplateKey, entry.Personalisation, ct);
        }

        switch (entry.TemplateKey)
        {
            case NotificationMailer.GenericTemplateKey:
                if (entry.Personalisation.GetValueOrDefault("body") is not { } body)
                {
                    return null;
                }

                var subject = entry.Personalisation.GetValueOrDefault("subject") ?? entry.Subject;
                var outcome = await mailer.SendRenderedAsync(
                    entry.Recipient, subject, body, entry.UnsubscribeUrl, entry.ClientReference, ct);
                return FromMailer(outcome);

            case NotificationMailer.ListSignupConfirmationTemplateKey:
                return await mailer.ResendListConfirmationAsync(entry.Recipient, entry.Personalisation, ct);

            case NotificationMailer.PageFollowConfirmationTemplateKey:
                return await mailer.ResendPageFollowConfirmationAsync(entry.Recipient, entry.Personalisation, ct);

            case NotificationMailer.PageFollowWelcomeTemplateKey:
                return await mailer.ResendPageFollowWelcomeAsync(entry.Recipient, entry.Personalisation, ct);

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
                outcome.Error is null ? null : EmailLogRecording.DescribeNotifyError(outcome.Error),
                MayHaveGone: !outcome.NotSent);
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
