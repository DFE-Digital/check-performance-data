using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Reads the pages that one digest email reports.</summary>
public interface IDigestItemReader
{
    /// <summary>
    /// The changes held for one recipient row of a digest send. A change whose page is deleted or
    /// not published, or whose follow ended after the digest was gathered, is not returned.
    /// </summary>
    Task<IReadOnlyList<DigestPageItem>> GetAsync(Guid digestRecipientId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds the daily and the weekly digest email: the pages that changed, a manage link and a link
/// that stops the emails about every page the person follows.
/// </summary>
public abstract class DigestEmailComposer(
    IDigestItemReader items, IOptions<NotifySettings> notifySettings, string kind) : INotificationEmailComposer
{
    public string Kind => kind;

    public async Task<ComposedEmail> ComposeAsync(
        ClaimedRecipient recipient, EmailComposeContext context, CancellationToken cancellationToken)
    {
        if (recipient.EmailTemplateVersionId is not { } versionId) return ComposedEmail.Skip("NoTemplate");

        var held = await items.GetAsync(recipient.RecipientId, cancellationToken);

        // Every page of the digest was unfollowed, deleted or unpublished after it was gathered. An
        // empty digest is never sent.
        if (held.Count == 0) return ComposedEmail.Skip("NothingToSend");

        var baseUrl = notifySettings.Value.LinkBaseUrl;
        var list = DigestItemsMarkdown.Build(held, baseUrl);
        if (!list.Sendable) return ComposedEmail.Refuse("Link rejected: a page link does not point at this service");

        if (!await context.RenewClaimAsync(cancellationToken)) return ComposedEmail.TakenBack;

        // Pages only: mailing lists the person joined stay.
        var token = await context.MintAsync(
            recipient.SubscriberId, SubscriberTokenScope.UnsubscribeAllPages, cancellationToken: cancellationToken);
        var unsubscribeUrl = EmailLinkRedaction.UnsubscribePath(token);

        var manageUrl = "/notifications";
        if (!recipient.SignedIn)
        {
            var manageToken = await context.MintAsync(
                recipient.SubscriberId, SubscriberTokenScope.ManagePreferences, cancellationToken: cancellationToken);
            manageUrl = EmailLinkRedaction.PreferencesPath(manageToken);
        }

        return ComposedEmail.Ready(
            versionId,
            new Dictionary<string, string?>
            {
                ["DigestItems"] = list.Markdown,
                ["ManageUrl"] = EmailLinkGuard.Absolute(manageUrl, baseUrl),
                ["UnsubscribeUrl"] = EmailLinkGuard.Absolute(unsubscribeUrl, baseUrl)
            },
            unsubscribeUrl);
    }
}

public sealed class DailyDigestEmailComposer(IDigestItemReader items, IOptions<NotifySettings> notifySettings)
    : DigestEmailComposer(items, notifySettings, NotificationSendKinds.DailyDigest);

public sealed class WeeklyDigestEmailComposer(IDigestItemReader items, IOptions<NotifySettings> notifySettings)
    : DigestEmailComposer(items, notifySettings, NotificationSendKinds.WeeklyDigest);
