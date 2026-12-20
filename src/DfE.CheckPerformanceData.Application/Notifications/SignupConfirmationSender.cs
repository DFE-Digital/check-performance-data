using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends one queued sign-up confirmation through <see cref="INotificationMailer"/>. The mailer
/// writes the email log row. A background service resolves this in a new scope for each email.
/// </summary>
public sealed class SignupConfirmationSender(
    INotificationMailer mailer, ISignupConfirmationGate gate, ILogger<SignupConfirmationSender> logger)
{
    public async Task SendAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        // The email may have waited in the queue. If the link has stopped working, or the address
        // has been suppressed or erased since, nothing is sent and no email log row is written.
        // Logged without the address.
        if (!await gate.IsStillWantedAsync(email, cancellationToken))
        {
            logger.LogInformation(
                "Skipped a queued sign-up confirmation for {Target}; the link no longer works or the " +
                "address is suppressed.", email.Target);
            return;
        }

        // An anonymous request's confirmation email never renders the name it was typed with. The
        // mailbox owner has not proved anything yet, so a stranger cannot put a name in their inbox.
        DirectSendResult result;
        try
        {
            result = email.Kind switch
            {
                SignupConfirmationKind.List => await mailer.SendListConfirmationAsync(
                    email.Email, email.Title, email.ConfirmUrl, SubscriberNames.None, cancellationToken),
                SignupConfirmationKind.Page => await mailer.SendPageFollowConfirmationAsync(
                    email.Email, email.Title, email.ConfirmUrl, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(email), email.Kind, "Unknown confirmation kind.")
            };
        }
        catch (Exception)
        {
            // Recorded whatever the caller's token says, so a repeat request sends a fresh link.
            // A cancelled send may have reached Notify, so it is marked like any other failure.
            await gate.RecordNotSentAsync(email, CancellationToken.None);
            throw;
        }

        // Recorded whatever the caller's token says: the outcome is known now. Only an email Notify
        // accepted counts as emailed. A mocked one went only to the log, so it is recorded as not
        // sent: once sending is on, a repeat request then sends a real link at once, rather than
        // keeping this one for its whole life.
        if (result == DirectSendResult.Sent)
        {
            await gate.RecordSentAsync(email, CancellationToken.None);
            return;
        }

        // NotSent and MayHaveGone are recorded the same way, on purpose. This only stamps the
        // failure time. It does not revoke the link, so a link that was in fact delivered still
        // works, source page included. A repeat request then sends a fresh link at once, so the
        // worst case is two confirmation emails. The follow welcome keeps its reservation when the
        // email may have gone, because it has a 24-hour wait to protect. A sign-up confirmation has
        // no such wait.
        await gate.RecordNotSentAsync(email, CancellationToken.None);

        if (result == DirectSendResult.Mocked)
        {
            logger.LogInformation(
                "A sign-up confirmation for {Target} was written to the log, not sent; GOV.UK Notify " +
                "is not sending emails.", email.Target);
            return;
        }

        // Logged without the address: an operator needs to know confirmations are not going out,
        // and does not need a log full of the addresses of people who tried to sign up.
        logger.LogWarning(
            "Could not send a sign-up confirmation for {Target}; a repeat request sends a fresh link.",
            email.Target);
    }
}
