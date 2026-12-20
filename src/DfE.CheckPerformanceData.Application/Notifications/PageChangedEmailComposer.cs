using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Builds the email that tells a follower that a page changed.</summary>
public sealed class PageChangedEmailComposer(
    IPageNodeService pages, IOptions<NotifySettings> notifySettings) : INotificationEmailComposer
{
    public const string SendKind = NotificationSendKinds.PageChanged;

    public string Kind => SendKind;

    public async Task<ComposedEmail> ComposeAsync(
        ClaimedRecipient recipient, EmailComposeContext context, CancellationToken cancellationToken)
    {
        if (recipient.EmailTemplateVersionId is not { } versionId || recipient.PageNodeId is not { } pageNodeId)
            return ComposedEmail.Skip("NoTemplate");

        // The person stopped following the page after the rows of this send were written. The
        // unsubscribe is the newer instruction, so nothing is sent.
        if (!recipient.StillFollowing) return ComposedEmail.Skip("Unsubscribed");

        // A page deleted between enqueue and drain comes back null. Skipped rather than failed:
        // there is nothing wrong with the send, the thing it was about has gone.
        var page = await pages.GetNodeByIdAsync(pageNodeId);
        if (page is null) return ComposedEmail.Skip("PageRemoved");

        // Unpublishing keeps the page but ends its live version, so a link to it would return 404.
        // The summary emails already leave such a page out.
        if (!await pages.IsPublishedAsync(pageNodeId)) return ComposedEmail.Skip("PageUnpublished");

        // The claim's time covers the whole batch, which can be slow. Renewed here, the lease
        // covers this send. When the renewal finds that another worker took the row back, that
        // worker sends it, so this one does not.
        if (!await context.RenewClaimAsync(cancellationToken)) return ComposedEmail.TakenBack;

        // Minted before rendering so the link guard sees the real unsubscribe URL rather than a
        // placeholder: the token and the rendered words are built from the same page in one pass.
        var links = await context.MintLinksAsync(
            recipient, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageNodeId,
            cancellationToken: cancellationToken);

        return ComposedEmail.Ready(
            versionId,
            PageChangedEmailValues.For(
                page.Title, page.Path, links.UnsubscribePath, notifySettings.Value.LinkBaseUrl, links.ManagePath),
            links.UnsubscribePath);
    }
}
