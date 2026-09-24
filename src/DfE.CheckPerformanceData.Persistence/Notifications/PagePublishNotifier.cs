using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Publishing a page and telling the people who follow it, as one decision.
//
// Publishing never notifies implicitly. An editor fixing a typo must not have to remember to opt
// out of emailing four thousand schools, so this is reached from its own button and its own
// confirmation page — and neither the ordinary publish nor unpublish comes anywhere near it.
//
// Which words go out, if any, is decided by the email rules rather than a hard-coded template key:
// a page offers "publish and notify" only when an enabled rule covers it and that rule's template
// is published.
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
    private readonly INotificationRuleService _rules;
    private readonly string? _linkBaseUrl;
    private readonly ISettingService? _settings;
    private readonly ILogger<PagePublishNotifier> _logger;

    public PagePublishNotifier(
        IPortalDbContext dbContext,
        IPageNodeService pageNodes,
        IEmailTemplateService templates,
        INotificationOutbox outbox,
        INotificationMailer mailer,
        IOptions<NotifySettings> notifySettings,
        INotificationRuleService rules,
        ISettingService? settings = null,
        ILogger<PagePublishNotifier>? logger = null)
    {
        _dbContext = dbContext;
        _pageNodes = pageNodes;
        _templates = templates;
        _outbox = outbox;
        _mailer = mailer;
        _rules = rules;
        _linkBaseUrl = notifySettings.Value.LinkBaseUrl;
        _settings = settings;
        _logger = logger ?? NullLogger<PagePublishNotifier>.Instance;
    }

    public Task<int> CountRecipientsAsync(Guid pageNodeId, CancellationToken cancellationToken = default) =>
        CountWatchersAsync(pageNodeId, cancellationToken);

    public async Task<bool> CanNotifyAsync(Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        var node = await _pageNodes.GetNodeByIdAsync(pageNodeId);
        if (node is null) return false;

        return await _rules.ResolveForPagePublishAsync(node.Path, cancellationToken) is not null;
    }

    public async Task<PublishAndNotifyPreview?> PreviewAsync(
        Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        var node = await _pageNodes.GetNodeByIdAsync(pageNodeId);
        if (node is null) return null;

        var count = await CountWatchersAsync(pageNodeId, cancellationToken);
        var rule = await _rules.ResolveForPagePublishAsync(node.Path, cancellationToken);

        var rendered = rule is null
            ? null
            : await _templates.RenderVersionByIdAsync(
                rule.TemplateVersionId,
                PageChangedEmailValues.For(node.Title, node.Path, null, _linkBaseUrl),
                cancellationToken);

        // A misconfigured LinkBaseUrl rejects a link at render time; treated the same as no
        // applicable rule — publish-and-notify must fail closed, not send a broken email.
        if (rendered is { IsSendable: false }) rendered = null;

        return new PublishAndNotifyPreview
        {
            PageNodeId = pageNodeId,
            PageTitle = node.Title,
            PagePath = node.Path,
            WatcherCount = count,
            Subject = rendered?.Subject,
            Body = rendered?.Body,
            TemplateVersionId = rule is not null && rendered is not null ? rule.TemplateVersionId : null,
            TemplateName = rule?.TemplateName,
            TemplateVersion = rule?.TemplateVersion,
            RuleKey = rule?.RuleKey,
            RuleName = rule?.RuleName,
            RecipientCeiling = await ReadRecipientCeilingAsync()
        };
    }

    public async Task<PublishAndNotifyResult> PublishAndNotifyAsync(
        Guid pageNodeId, int approvedCount, string? approvedRuleKey, Guid? approvedTemplateVersionId,
        string? userId, bool overrideCeiling = false, CancellationToken cancellationToken = default)
    {
        var preview = await PreviewAsync(pageNodeId, cancellationToken);
        if (preview is null) return PublishAndNotifyResult.NoSuchPage;

        // No rule covers this page at all: nobody to tell, nothing to say.
        if (preview.RuleKey is null) return PublishAndNotifyResult.NoRule;

        // The editor approved the rule — and the exact words behind it — shown on the confirmation
        // screen. A missing or blank key means the confirmation page never carried one (a stale
        // render from before this field existed, or a client that dropped it), and must not be
        // treated as "nothing to compare against": it is refused the same as a genuine mismatch.
        if (string.IsNullOrWhiteSpace(approvedRuleKey) ||
            !string.Equals(approvedRuleKey, preview.RuleKey, StringComparison.Ordinal))
            return PublishAndNotifyResult.RuleChanged;

        // Same rule, but a rule re-scoped to a different template, or republished with a newer
        // version, between the confirmation screen loading and the button being pressed is also a
        // different decision, and it is theirs to take again — same reasoning as the count-drift
        // guard below. Compared only when a version currently resolves at all: when it does not,
        // the check below this one is what reports that (NoTemplate), not a stale mismatch here.
        if (preview.TemplateVersionId is not null && approvedTemplateVersionId != preview.TemplateVersionId)
            return PublishAndNotifyResult.RuleChanged;

        // The rule resolved but its words could not be rendered (an extreme race: the version was
        // removed between resolving the rule and rendering it moments later). Refused rather than
        // publishing quietly, because an editor who pressed "publish and notify" and got a silent
        // publish would reasonably believe the emails went out.
        if (preview.TemplateVersionId is null || preview.Subject is null)
            return PublishAndNotifyResult.NoTemplate;

        // The editor approved a number, not a button. A page that went from forty watchers to nine
        // hundred between the confirmation page loading and the button being pressed is a different
        // decision, and it is theirs to take again.
        if (HasDrifted(approvedCount, preview.WatcherCount))
            return PublishAndNotifyResult.CountDrifted;

        // The backstop for an audience that resolves to "everyone": an admin-set ceiling, plus a
        // median-relative anomaly check that only warns (it never blocks) so an unusually large but
        // legitimate send still goes out.
        var trailing = await _dbContext.NotificationSends
            .OrderByDescending(s => s.CreatedAtUtc)
            .Take(SendVolumeGuard.TrailingSends)
            .Select(s => s.RecipientCount)
            .ToListAsync(cancellationToken);
        var verdict = SendVolumeGuard.Evaluate(preview.WatcherCount, preview.RecipientCeiling, trailing);

        if (verdict.ExceedsCeiling && !overrideCeiling)
        {
            _logger.LogWarning(
                "Refused a send to {RecipientCount} people for page {PageNodeId}: above the ceiling of {Ceiling}",
                preview.WatcherCount, pageNodeId, preview.RecipientCeiling);
            return PublishAndNotifyResult.RecipientCeilingExceeded;
        }

        if (verdict.ExceedsCeiling)
        {
            _logger.LogWarning(
                "A send to {RecipientCount} people for page {PageNodeId} exceeded the ceiling of " +
                "{Ceiling} and was confirmed explicitly", preview.WatcherCount, pageNodeId, preview.RecipientCeiling);
        }

        if (verdict.IsAnomalous)
        {
            _logger.LogWarning(
                "A send to {RecipientCount} people for page {PageNodeId} is {Multiple:0.0} times the " +
                "median of the last {Count} sends ({Median})", preview.WatcherCount, pageNodeId,
                preview.WatcherCount / verdict.TrailingMedian!.Value, trailing.Count, verdict.TrailingMedian);
        }

        // Publish first, queue second, both in one transaction: a page must never be announced
        // without actually being live, and a failure to queue must not leave it published and
        // silently unannounced.
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            await _pageNodes.PublishDraftAsync(pageNodeId, userId);

            await _outbox.EnqueuePageChangeAsync(
                pageNodeId, preview.Subject, preview.TemplateVersionId, userId, preview.RuleKey,
                cancellationToken);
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

    // Floored at 1, no upper clamp: an admin setting is trusted, the same convention every other
    // paged-rows setting in this codebase already follows.
    private async Task<int> ReadRecipientCeilingAsync()
    {
        if (_settings is null) return int.Parse(
            SettingDefinitions.Find(SettingKeys.NotificationsMaxRecipientsPerSend)!.DefaultValue);

        return Math.Max(1, await _settings.GetIntAsync(SettingKeys.NotificationsMaxRecipientsPerSend));
    }
}
