using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends one queued sign-up confirmation through <see cref="INotificationMailer"/>. The mailer
/// writes the email log row. A background service resolves this in a new scope for each email.
/// </summary>
public sealed class SignupConfirmationSender(
    INotificationMailer mailer, ILogger<SignupConfirmationSender> logger)
{
    public async Task SendAsync(SignupConfirmationEmail email, CancellationToken cancellationToken)
    {
        // An anonymous request's confirmation email never renders the name it was typed with. The
        // mailbox owner has not proved anything yet, so a stranger cannot put a name in their inbox.
        var sent = email.Kind switch
        {
            SignupConfirmationKind.List => await mailer.SendListConfirmationAsync(
                email.Email, email.Title, email.ConfirmUrl, SubscriberNames.None, cancellationToken),
            SignupConfirmationKind.Page => await mailer.SendPageFollowConfirmationAsync(
                email.Email, email.Title, email.ConfirmUrl, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(email), email.Kind, "Unknown confirmation kind.")
        };

        if (!sent)
        {
            // Logged without the address: an operator needs to know confirmations are not going
            // out, and does not need a log full of the addresses of people who tried to sign up.
            logger.LogWarning(
                "Could not send a sign-up confirmation for {Target}; the subscriber and token were " +
                "written, so the person can be sent a fresh link.", email.Target);
        }
    }
}
