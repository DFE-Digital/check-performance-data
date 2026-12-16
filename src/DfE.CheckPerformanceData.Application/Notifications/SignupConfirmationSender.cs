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
        bool sent;
        try
        {
            sent = email.Kind switch
            {
                SignupConfirmationKind.List => await mailer.SendListConfirmationAsync(
                    email.Email, email.Title, email.ConfirmUrl, SubscriberNames.None, cancellationToken),
                SignupConfirmationKind.Page => await mailer.SendPageFollowConfirmationAsync(
                    email.Email, email.Title, email.ConfirmUrl, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(email), email.Kind, "Unknown confirmation kind.")
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No email holds the link. Revoked whatever the caller's token says, so a repeat request
            // sends a fresh one.
            await gate.RecordNotSentAsync(email, CancellationToken.None);
            throw;
        }

        // Recorded whatever the caller's token says: the outcome is known now.
        if (sent)
        {
            await gate.RecordSentAsync(email, CancellationToken.None);
            return;
        }

        await gate.RecordNotSentAsync(email, CancellationToken.None);

        // Logged without the address: an operator needs to know confirmations are not going out,
        // and does not need a log full of the addresses of people who tried to sign up.
        logger.LogWarning(
            "Could not send a sign-up confirmation for {Target}; the link was revoked, so a repeat " +
            "request sends a fresh one.", email.Target);
    }
}
