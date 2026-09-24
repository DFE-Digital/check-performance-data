using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Publishing a page and telling the people who follow it, as one decision.
//
// Publishing never notifies implicitly. An editor fixing a typo must not have to remember to opt
// out of emailing four thousand schools, so this is reached from its own button and its own
// confirmation page — and neither the ordinary publish nor unpublish comes anywhere near it.
public sealed class PagePublishNotifier : IPagePublishNotifier
{
    // How far the live count may drift from the one the editor approved before the send is
    // refused. Proportional for a large audience, absolute for a small one — ten per cent of forty
    // is four, which is too tight to be useful, and fifty out of forty thousand is noise.
    private const double DriftFraction = 0.10;
    private const int DriftFloor = 50;

    private readonly IPortalDbContext _dbContext;
    private readonly IPageNodeService _pageNodes;
    private readonly IEmailTemplateService _templates;
    private readonly INotificationOutbox _outbox;
    private readonly INotificationMailer _mailer;
    private readonly string? _linkBaseUrl;

    public PagePublishNotifier(
        IPortalDbContext dbContext,
        IPageNodeService pageNodes,
        IEmailTemplateService templates,
        INotificationOutbox outbox,
        INotificationMailer mailer,
        IOptions<NotifySettings> notifySettings)
    {
        _dbContext = dbContext;
        _pageNodes = pageNodes;
        _templates = templates;
        _outbox = outbox;
        _mailer = mailer;
        _linkBaseUrl = notifySettings.Value.LinkBaseUrl;
    }

    public Task<int> CountRecipientsAsync(Guid pageNodeId, CancellationToken cancellationToken = default) =>
        CountWatchersAsync(pageNodeId, cancellationToken);

    public async Task<PublishAndNotifyPreview?> PreviewAsync(
        Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        var node = await _pageNodes.GetNodeByIdAsync(pageNodeId);
        if (node is null) return null;

        var count = await CountWatchersAsync(pageNodeId, cancellationToken);
        var template = await _templates.GetByKeyAsync(
            IPagePublishNotifier.PageChangedTemplateKey, cancellationToken);

        var rendered = template?.PublishedVersion is null
            ? null
            : await _templates.RenderPublishedAsync(
                IPagePublishNotifier.PageChangedTemplateKey,
                PageChangedEmailValues.For(node.Title, node.Path, null, _linkBaseUrl),
                cancellationToken);

        // A misconfigured LinkBaseUrl rejects a link at render time; treated the same as no
        // published template — publish-and-notify must fail closed, not send a broken email.
        if (rendered is { IsSendable: false }) rendered = null;

        Guid? versionId = null;
        if (template?.PublishedVersion is { } published)
        {
            versionId = await _dbContext.EmailTemplateVersions
                .Where(v => v.EmailTemplateId == template.Id && v.VersionId == published)
                .Select(v => (Guid?)v.Id)
                .SingleOrDefaultAsync(cancellationToken);
        }

        return new PublishAndNotifyPreview
        {
            PageNodeId = pageNodeId,
            PageTitle = node.Title,
            PagePath = node.Path,
            WatcherCount = count,
            Subject = rendered?.Subject,
            Body = rendered?.Body,
            TemplateVersionId = versionId,
            TemplateName = template?.Name,
            TemplateVersion = template?.PublishedVersion
        };
    }

    public async Task<PublishAndNotifyResult> PublishAndNotifyAsync(
        Guid pageNodeId, int approvedCount, string? userId,
        CancellationToken cancellationToken = default)
    {
        var preview = await PreviewAsync(pageNodeId, cancellationToken);
        if (preview is null) return PublishAndNotifyResult.NoSuchPage;

        // No published template means there are no words to send. Refused rather than publishing
        // quietly, because an editor who pressed "publish and notify" and got a silent publish
        // would reasonably believe the emails went out.
        if (preview.TemplateVersionId is null || preview.Subject is null)
            return PublishAndNotifyResult.NoTemplate;

        // The editor approved a number, not a button. A page that went from forty watchers to nine
        // hundred between the confirmation page loading and the button being pressed is a different
        // decision, and it is theirs to take again.
        if (HasDrifted(approvedCount, preview.WatcherCount))
            return PublishAndNotifyResult.CountDrifted;

        // Publish first, queue second, both in one transaction: a page must never be announced
        // without actually being live, and a failure to queue must not leave it published and
        // silently unannounced.
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            await _pageNodes.PublishDraftAsync(pageNodeId, userId);

            await _outbox.EnqueuePageChangeAsync(
                pageNodeId, preview.Subject, preview.TemplateVersionId, userId, cancellationToken);
        }, cancellationToken);

        return PublishAndNotifyResult.Published;
    }

    public async Task<bool> SendMeACopyAsync(
        Guid pageNodeId, string email, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;

        var preview = await PreviewAsync(pageNodeId, cancellationToken);
        if (preview?.Subject is null || preview.Body is null) return false;

        // No unsubscribe link: this is not a subscription email, it is a proof to the person who is
        // about to authorise one. Giving it a working unsubscribe link would let an editor
        // accidentally unsubscribe themselves from something they never joined.
        var outcome = await _mailer.SendRenderedAsync(
            email,
            $"[Preview] {preview.Subject}",
            preview.Body,
            unsubscribeUrl: null,
            clientReference: "page-change-preview",
            cancellationToken);

        return outcome.Succeeded;
    }

    // ── Internals ───────────────────────────────────────────────────────────

    // Matches the audience the outbox will actually write rows for: an address-level suppression
    // (see AddressSuppression) and unconfirmed subscribers are excluded here too, so the number the
    // editor approves is the number of people who receive an email.
    private Task<int> CountWatchersAsync(Guid pageNodeId, CancellationToken cancellationToken) =>
        _dbContext.PageSubscriptions
            .CountAsync(s => s.PageNodeId == pageNodeId
                          && s.Subscriber.ConfirmedAtUtc != null
                          && !AddressSuppression.SuppressedEmails(_dbContext).Contains(s.Subscriber.EmailNormalised),
                cancellationToken);

    private static bool HasDrifted(int approved, int live)
    {
        var allowance = Math.Max(DriftFloor, (int)Math.Ceiling(approved * DriftFraction));
        return Math.Abs(live - approved) > allowance;
    }
}
