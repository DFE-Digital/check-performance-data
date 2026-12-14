using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What a list welcome email says about the list and the person who joined it.</summary>
public sealed record ListWelcomeDetails(string ListName, string? FirstName, string? LastName);

/// <summary>Reads the words of a list welcome at send time.</summary>
public interface IListWelcomeDetailsReader
{
    /// <summary>
    /// The list name and the names stored on the membership of the address. Null when the list is
    /// deleted or no membership remains.
    /// </summary>
    Task<ListWelcomeDetails?> GetAsync(
        Guid mailingListId, Guid subscriberId, CancellationToken cancellationToken = default);
}

/// <summary>Builds the email that welcomes a person to a mailing list they have just joined.</summary>
public sealed class ListWelcomeEmailComposer(
    IListWelcomeDetailsReader details, IOptions<NotifySettings> notifySettings) : INotificationEmailComposer
{
    public const string SendKind = NotificationSendKinds.ListWelcome;

    public string Kind => SendKind;

    public async Task<ComposedEmail> ComposeAsync(
        ClaimedRecipient recipient, EmailComposeContext context, CancellationToken cancellationToken)
    {
        if (recipient.EmailTemplateVersionId is not { } versionId || recipient.MailingListId is not { } listId)
            return ComposedEmail.Skip("NoTemplate");

        // The person left the list after the rows of this send were written. The leave is the
        // newer instruction, so nothing is sent.
        if (!recipient.StillFollowing) return ComposedEmail.Skip("Unsubscribed");

        var found = await details.GetAsync(listId, recipient.SubscriberId, cancellationToken);
        if (found is null) return ComposedEmail.Skip("ListRemoved");

        if (!await context.RenewClaimAsync(cancellationToken)) return ComposedEmail.TakenBack;

        var token = await context.MintAsync(
            recipient.SubscriberId, SubscriberTokenScope.UnsubscribeList,
            mailingListId: listId, cancellationToken: cancellationToken);
        var unsubscribeUrl = EmailLinkRedaction.UnsubscribePath(token);

        string manageUrl = "/notifications";
        if (!recipient.SignedIn)
        {
            var manageToken = await context.MintAsync(
                recipient.SubscriberId, SubscriberTokenScope.ManagePreferences, cancellationToken: cancellationToken);
            manageUrl = EmailLinkRedaction.PreferencesPath(manageToken);
        }

        var baseUrl = notifySettings.Value.LinkBaseUrl;
        return ComposedEmail.Ready(
            versionId,
            new Dictionary<string, string?>
            {
                ["ListName"] = found.ListName,
                ["FirstName"] = found.FirstName,
                ["LastName"] = found.LastName,
                ["ManageUrl"] = EmailLinkGuard.Absolute(manageUrl, baseUrl),
                ["UnsubscribeUrl"] = EmailLinkGuard.Absolute(unsubscribeUrl, baseUrl)
            },
            unsubscribeUrl);
    }
}
