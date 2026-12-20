namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Builds the email for one send kind. The outbox drain does the work that every kind shares:
/// the suppression check, the claim renewal, the send and the handling of the outcome. A composer
/// does the one step that differs by kind: what to skip, which links to mint and which words to
/// fill in. Register one composer for each send kind.
/// </summary>
public interface INotificationEmailComposer
{
    /// <summary>The send kind this composer handles, as stored on the send.</summary>
    string Kind { get; }

    /// <summary>
    /// Builds the email for the recipient. It makes no change before it calls
    /// <see cref="EmailComposeContext.RenewClaimAsync"/>, and it mints every link through the
    /// context so that the drain can revoke the links of an email that was not sent.
    /// </summary>
    Task<ComposedEmail> ComposeAsync(
        ClaimedRecipient recipient, EmailComposeContext context, CancellationToken cancellationToken);
}
