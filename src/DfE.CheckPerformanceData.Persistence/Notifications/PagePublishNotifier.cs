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
using Npgsql;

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
    private readonly TestSendRateLimits _testSendRateLimits;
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
        TestSendRateLimits testSendRateLimits,
        ISettingService? settings = null,
        ILogger<PagePublishNotifier>? logger = null)
    {
        _dbContext = dbContext;
        _pageNodes = pageNodes;
        _templates = templates;
        _outbox = outbox;
        _mailer = mailer;
        _rules = rules;
        _testSendRateLimits = testSendRateLimits;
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
        var target = await _pageNodes.GetPublishTargetAsync(pageNodeId);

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
            TargetVersion = target?.VersionId,
            TargetMinorVersion = target?.MinorVersion,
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

    private const string AnnouncedVersionIndex = "ux_notification_sends_page_node_version_announced";

    public Task<PublishAndNotifyOutcome> PublishAndNotifyAsync(
        Guid pageNodeId, PublishAndNotifyApproval approval, string? userId,
        CancellationToken cancellationToken = default) =>
        PublishAndNotifyCoreAsync(
            pageNodeId, approval.Count, approval.RuleKey, approval.TemplateVersionId, userId,
            approval.OverrideCeiling, approval.TargetVersion, approval.TargetMinorVersion, cancellationToken,
            approval.ApprovedBy);

    private async Task<PublishAndNotifyOutcome> PublishAndNotifyCoreAsync(
        Guid pageNodeId, int approvedCount, string? approvedRuleKey, Guid? approvedTemplateVersionId,
        string? userId, bool overrideCeiling, int? approvedTargetVersion, int? approvedTargetMinorVersion,
        CancellationToken cancellationToken, string? approvedBy = null)
    {
        var preview = await PreviewAsync(pageNodeId, cancellationToken);
        if (preview is null) return PublishAndNotifyResult.NoSuchPage;

        // No rule covers this page at all: nobody to tell, nothing to say.
        if (preview.RuleKey is null) return PublishAndNotifyResult.NoRule;

        // The editor approved the rule — and the exact words behind it — shown on the confirmation
        // screen. A missing or blank key means the confirmation page did not carry one at all (a
        // client that dropped the field), and must not be treated as "nothing to compare against":
        // it is refused the same as a genuine mismatch.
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

        // The confirmation screen names the page version that goes live, and the editor approves
        // that version and its words. A newer version, or a working-draft save of the same version
        // (which changes its minor version), saved while the screen was open is a different
        // decision. A missing value is refused too, unless the screen named no version either.
        if (approvedTargetVersion != preview.TargetVersion
            || (preview.TargetVersion is not null && approvedTargetMinorVersion != preview.TargetMinorVersion))
            return PublishAndNotifyResult.PageVersionChanged;

        // The editor approved a number, not a button. A page that went from forty watchers to nine
        // hundred between the confirmation page loading and the button being pressed is a different
        // decision, and it is theirs to take again.
        if (HasDrifted(approvedCount, preview.WatcherCount))
            return PublishAndNotifyResult.CountDrifted;

        // The backstop for an audience that resolves to "everyone": an admin-set ceiling, plus a
        // median-relative anomaly check that only warns (it never blocks) so an unusually large but
        // legitimate send still goes out. The median reads page announcements only: a welcome or a
        // summary goes to one person, and would pull the median down.
        var trailing = await _dbContext.NotificationSends
            .Where(s => s.Kind == NotificationSendKinds.PageChanged)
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
        // silently unannounced. The version lock is taken first, inside the same transaction and
        // before anything that locks a send or recipient row — the one row lock this module ever
        // takes on a template version (see the lock-order comment on NotificationOutbox) — so a
        // delete that is mid-flight on the same version can never race this enqueue: whichever
        // commits first is the one the other sees.
        var versionStillUsable = true;
        Guid? sendId = null;
        var queuedCount = 0;
        try
        {
            await _dbContext.ExecuteInTransactionAsync(async () =>
            {
                // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault,
                // including a deadlock (40P01) from the enqueue's own subscriber-row locking racing a
                // concurrent erasure or merge. Without clearing, a prior attempt's Added NotificationSend
                // and recipient rows would still be tracked, and the retry's own Add calls would save a
                // second set alongside them — or fail with a 23503 if the earlier attempt's subscriber
                // has since been deleted from under it.
                _dbContext.ChangeTracker.Clear();

                var found = await _dbContext.Database
                    .SqlQuery<int>($"""
                        SELECT 1 AS "Value" FROM email_template_versions v
                        JOIN email_templates t ON t.id = v.email_template_id
                        WHERE v.id = {preview.TemplateVersionId} AND v.deleted_at_utc IS NULL
                          AND t.archived_at_utc IS NULL
                          AND (v.publish_to_utc IS NULL OR v.publish_to_utc > now())
                        FOR SHARE
                        """)
                    .SingleOrDefaultAsync(cancellationToken);
                if (found == 0)
                {
                    versionStillUsable = false;
                    return;
                }

                // The checks above ran before this transaction. The approved version row is locked
                // here, so a working-draft save waits until this commits, and its words are checked
                // again. Then exactly that row must be the one that goes live.
                Guid? approvedVersionRowId = null;
                if (preview.TargetVersion is { } targetVersion)
                {
                    var locked = await _dbContext.Database
                        .SqlQuery<LockedPageVersion>($"""
                            SELECT "Id", "MinorVersion" FROM "PageNodeVersions"
                            WHERE "PageNodeId" = {pageNodeId} AND "VersionId" = {targetVersion}
                            FOR UPDATE
                            """)
                        .SingleOrDefaultAsync(cancellationToken);
                    if (locked is null || locked.MinorVersion != approvedTargetMinorVersion)
                        throw new ApprovalNoLongerHolds(PublishAndNotifyResult.PageVersionChanged);
                    approvedVersionRowId = locked.Id;
                }

                var publishedVersionId = await _pageNodes.PublishDraftAsync(pageNodeId, userId);
                if (approvedVersionRowId is not null && publishedVersionId != approvedVersionRowId)
                    throw new ApprovalNoLongerHolds(PublishAndNotifyResult.PageVersionChanged);

                sendId = await _outbox.EnqueuePageChangeAsync(
                    pageNodeId, preview.Subject, preview.TemplateVersionId, approvedBy ?? userId, preview.RuleKey,
                    recipientCeilingConfirmed: verdict.ExceedsCeiling && overrideCeiling,
                    pageNodeVersionId: publishedVersionId,
                    cancellationToken: cancellationToken);

                // The audience is read again inside the transaction. The number the outbox wrote is
                // the number of inboxes, and it must still agree with what the editor approved.
                var queued = sendId is { } id
                    ? await _dbContext.NotificationSends.Where(s => s.Id == id)
                        .Select(s => s.RecipientCount).SingleAsync(cancellationToken)
                    : 0;
                queuedCount = queued;
                if (HasDrifted(approvedCount, queued))
                    throw new ApprovalNoLongerHolds(PublishAndNotifyResult.CountDrifted);
                if (SendVolumeGuard.Evaluate(queued, preview.RecipientCeiling, trailing).ExceedsCeiling
                    && !overrideCeiling)
                    throw new ApprovalNoLongerHolds(PublishAndNotifyResult.RecipientCeilingExceeded);
            }, cancellationToken);
        }
        catch (ApprovalNoLongerHolds refused)
        {
            // The transaction rolled back: nothing published, nothing queued.
            _dbContext.ChangeTracker.Clear();
            _logger.LogWarning(
                "Refused to publish and notify page {PageNodeId}: {Result} inside the transaction",
                pageNodeId, refused.Result);
            return refused.Result;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: AnnouncedVersionIndex
        })
        {
            // A double click, a browser resubmit or a second editor: another send already announces
            // this version. The transaction rolled back, so this request published nothing again and
            // queued nothing. The unique index decides, so two requests at the same moment cannot
            // both pass a check.
            _dbContext.ChangeTracker.Clear();
            _logger.LogWarning(
                "Refused a second announcement of the same version of page {PageNodeId}", pageNodeId);
            return PublishAndNotifyResult.AlreadyAnnounced;
        }

        if (!versionStillUsable) return PublishAndNotifyResult.NoTemplate;

        // The outbox queues nothing for an empty audience. The page is live, but nobody was told.
        return sendId is null
            ? PublishAndNotifyResult.PublishedNobodyToNotify
            : new PublishAndNotifyOutcome(PublishAndNotifyResult.Published, queuedCount);
    }

    public async Task<PreviewCopyResult> SendMeACopyAsync(
        Guid pageNodeId, string email, string? sentBy = null, string? userId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email)) return PreviewCopyResult.NotSent;

        // A bounced or blocked address stays blocked for test sends too: mailing it again harms the
        // service's sender reputation. Checked before the preview and the limits, so it costs nothing.
        if (EmailAddressNormaliser.TryNormalise(email, out var normalised) &&
            await AddressSuppression.IsSuppressedAsync(_dbContext, normalised, cancellationToken))
        {
            _logger.LogInformation("Preview email for page {PageNodeId} not sent: the address is suppressed", pageNodeId);
            return PreviewCopyResult.Suppressed;
        }

        var preview = await PreviewAsync(pageNodeId, cancellationToken);
        if (preview?.Subject is null || preview.Body is null) return PreviewCopyResult.NotSent;

        // The same allowance as the other test sends (isSelf: the address is the editor's own, so
        // the per-address limit does not apply). Checked after the preview, so a page with nothing
        // to send does not spend any of it.
        var limitKey = string.IsNullOrWhiteSpace(userId) ? email : userId;
        if (await _testSendRateLimits.CheckAsync(limitKey, isSelf: true, addressHash: null, cancellationToken) is { } refusal)
        {
            _logger.LogWarning(
                "Preview email for page {PageNodeId} refused by the {Limit} limit", pageNodeId, refusal.Limit);
            return PreviewCopyResult.RateLimited;
        }

        // No unsubscribe link: this is not a subscription email, it is a proof to the person who is
        // about to authorise one. Giving it a working unsubscribe link would let an editor
        // accidentally unsubscribe themselves from something they never joined.
        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(sentBy))
        {
            outcome = await _mailer.SendRenderedAsync(
                email,
                $"[Preview] {preview.Subject}",
                preview.Body,
                unsubscribeUrl: null,
                clientReference: "page-change-preview",
                cancellationToken);
        }

        // A mocked send succeeded as far as the mailer is concerned, but nobody got an email.
        return outcome switch
        {
            { Succeeded: true, Mocked: true } => PreviewCopyResult.Mocked,
            { Succeeded: true } => PreviewCopyResult.Sent,
            _ => PreviewCopyResult.NotSent
        };
    }

    // ── Internals ───────────────────────────────────────────────────────────

    // Thrown inside the transaction to roll it back when a check made before it no longer holds.
    private sealed class ApprovalNoLongerHolds(PublishAndNotifyResult result) : Exception
    {
        public PublishAndNotifyResult Result { get; } = result;
    }

    private sealed class LockedPageVersion
    {
        public Guid Id { get; init; }
        public int MinorVersion { get; init; }
    }

    // The same audience query the outbox enqueues from, counted by distinct address rather than by
    // row — so the number the editor approves is the number of inboxes reached, which is what
    // EnqueuePageChangeAsync actually writes rows for once two accounts sharing a mailbox collapse
    // to one.
    private Task<int> CountWatchersAsync(Guid pageNodeId, CancellationToken cancellationToken) =>
        PageChangeAudience.CountAsync(_dbContext, pageNodeId, cancellationToken);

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
