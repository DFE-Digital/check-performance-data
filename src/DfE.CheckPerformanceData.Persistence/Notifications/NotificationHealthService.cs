using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Every row this reports is a failure mode that is otherwise silent by design: a sign-up widget
// pointing at a missing list renders nothing rather than erroring, an unpublished template draft
// changes nothing until someone remembers to publish it, a stuck send just sits there. This is the
// one read that surfaces all of them together.
public sealed class NotificationHealthService : INotificationHealthService
{
    internal const int MaxStuckSends = 50;

    private readonly IPortalDbContext _dbContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NotificationHealthService> _logger;
    private readonly INotifyRuntime? _notifyRuntime;

    public NotificationHealthService(
        IPortalDbContext dbContext,
        TimeProvider? timeProvider = null,
        ILogger<NotificationHealthService>? logger = null,
        INotifyRuntime? notifyRuntime = null)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<NotificationHealthService>.Instance;
        _notifyRuntime = notifyRuntime;
    }

    public async Task<NotificationHealthReport> GetReportAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var widgets = await FindMisconfiguredWidgetsAsync(ct);
        var windows = await EmailTemplateLiveVersions.WindowsAsync(_dbContext, null, ct);
        var templates = await _dbContext.EmailTemplates
            .Where(t => t.ArchivedAtUtc == null)
            .Select(t => new TemplateRow(t.Id, t.Key, t.Name))
            .ToListAsync(ct);
        var enabledRuleKeys = await _dbContext.NotificationRules
            .Where(r => r.IsEnabled)
            .Select(r => r.EmailTemplateKey)
            .ToListAsync(ct);
        var requiredKeys = EmailTemplateCatalogue.SystemTemplates.Select(s => s.Key)
            .Concat(enabledRuleKeys)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var templateDrafts = FindTemplateDrafts(templates, windows, now);
        var templateGaps = FindTemplateGaps(templates, windows, requiredKeys, now);
        var suppressed = await AddressSuppression.SuppressedEmails(_dbContext).CountAsync(ct);
        var (sharedCount, sharedMasked) = await FindSharedAddressesAsync(ct);
        var (unconfirmedCount, oldestUnconfirmed) = await FindUnconfirmedSignupsAsync(now, ct);
        var stuckSends = await FindStuckSendsAsync(now, ct);
        var sendingHeld = _notifyRuntime is not null
            && (await _notifyRuntime.GetStateAsync(ct)).Outbox == OutboxBehaviour.Hold;

        // The pause the outbox writes after repeated Notify failures (NotificationOutbox.PauseAsync).
        // It lives on the settings row, not in the runtime state, so the hold above never sees it.
        // One that has ended is not a pause.
        var pausedUntil = await _dbContext.NotifyServiceSettings
            .Where(s => s.OutboxPausedUntilUtc != null && s.OutboxPausedUntilUtc > now)
            .Select(s => s.OutboxPausedUntilUtc)
            .FirstOrDefaultAsync(ct);

        return new NotificationHealthReport(
            widgets, templateDrafts, templateGaps, suppressed, sharedCount, sharedMasked,
            unconfirmedCount, oldestUnconfirmed, stuckSends, sendingHeld, pausedUntil);
    }

    // Sign-up widgets pointing at a missing, blank or closed list.
    private async Task<IReadOnlyList<MisconfiguredWidget>> FindMisconfiguredWidgetsAsync(CancellationToken ct)
    {
        var lists = await _dbContext.MailingLists
            .Select(l => new { l.Key, l.IsActive })
            .ToDictionaryAsync(l => l.Key, l => l.IsActive, ct);

        var versions = await _dbContext.PageNodeVersions
            .Where(v => v.IsCurrent && v.PageNode.DeletedDate == null && v.Content.Contains("\"subscribe\""))
            .Select(v => new { v.PageNodeId, v.PageNode.Title, v.PageNode.Path, v.Content })
            .ToListAsync(ct);

        var result = new List<MisconfiguredWidget>();

        foreach (var version in versions)
        {
            IReadOnlyList<ContentNode>? tree;
            try
            {
                tree = ContentPageJson.Deserialize(version.Content);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Could not parse content for page {PageNodeId} while scanning for " +
                    "sign-up widgets; skipped.", version.PageNodeId);
                continue;
            }

            if (tree is null) continue;

            foreach (var widget in ContentTreeWalker.AllWidgets(tree))
            {
                if (widget.Type != "subscribe") continue;
                if (SubscribeModes.Parse(widget.GetString("mode")) != SubscribeMode.List) continue;

                var key = widget.GetString("listKey")?.Trim().ToLowerInvariant();

                if (string.IsNullOrEmpty(key))
                {
                    result.Add(new MisconfiguredWidget(
                        version.PageNodeId, version.Title, version.Path, string.Empty,
                        MisconfiguredWidgetReason.NoListKey));
                }
                else if (!lists.TryGetValue(key, out var isActive))
                {
                    result.Add(new MisconfiguredWidget(
                        version.PageNodeId, version.Title, version.Path, key,
                        MisconfiguredWidgetReason.NoSuchList));
                }
                else if (!isActive)
                {
                    result.Add(new MisconfiguredWidget(
                        version.PageNodeId, version.Title, version.Path, key,
                        MisconfiguredWidgetReason.ListClosed));
                }
            }
        }

        return result;
    }

    // A template whose highest non-deleted version has no dates (matches EmailTemplateService's own
    // draft rule: the highest non-deleted version, only when it has never been given dates).
    private static List<TemplateDraftRow> FindTemplateDrafts(
        IEnumerable<TemplateRow> templates, IReadOnlyDictionary<Guid, List<PageVersionWindow>> windows, DateTime now)
    {
        var rows = new List<TemplateDraftRow>();
        foreach (var t in templates)
        {
            var w = windows.GetValueOrDefault(t.Id, []);
            if (w.Count == 0) continue;

            var highest = w.OrderByDescending(x => x.VersionId).First();
            if (highest.PublishFrom is not null) continue;

            var live = LiveVersionResolver.Resolve(w, now);
            rows.Add(new TemplateDraftRow(t.Key, t.Name, highest.VersionId, live));
        }

        return rows;
    }

    // (a) nothing live at all, or (b) the live version ends within a week and nothing takes over —
    // the two ways a template can go silent without anyone having deleted or unpublished anything.
    private static List<TemplateGapRow> FindTemplateGaps(
        IEnumerable<TemplateRow> templates, IReadOnlyDictionary<Guid, List<PageVersionWindow>> windows,
        IReadOnlySet<string> requiredKeys, DateTime now)
    {
        var horizon = now.AddDays(7);
        var rows = new List<TemplateGapRow>();

        foreach (var t in templates)
        {
            var w = windows.GetValueOrDefault(t.Id, []);
            var liveId = LiveVersionResolver.Resolve(w, now);
            var isRequired = requiredKeys.Contains(t.Key);

            if (liveId is null)
            {
                var next = EmailTemplateLiveVersions.NextScheduled(w, now);
                rows.Add(new TemplateGapRow(
                    t.Key, t.Name, isRequired, null, null, next?.VersionId, next?.PublishFrom));
                continue;
            }

            var live = w.Single(x => x.VersionId == liveId);
            if (live.PublishTo is { } endsUtc && endsUtc <= horizon && LiveVersionResolver.Resolve(w, endsUtc) is null)
            {
                var next = EmailTemplateLiveVersions.NextScheduled(w, now);
                rows.Add(new TemplateGapRow(
                    t.Key, t.Name, isRequired, liveId, endsUtc, next?.VersionId, next?.PublishFrom));
            }
        }

        return rows;
    }

    private sealed record TemplateRow(Guid Id, string Key, string Name);

    // One address held by more than one signed-in account.
    private async Task<(int Count, IReadOnlyList<string> Masked)> FindSharedAddressesAsync(CancellationToken ct)
    {
        // Counted in the database, and only the ten shown are read, in a fixed order.
        var shared = _dbContext.Subscribers
            .Where(s => s.UserSub != null)
            .GroupBy(s => s.EmailNormalised)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);
        var count = await shared.CountAsync(ct);
        var firstTen = count == 0 ? new List<string>() : await shared.OrderBy(e => e).Take(10).ToListAsync(ct);

        return (count, firstTen.Select(RecipientMask.Mask).ToList());
    }

    // Live confirm-address tokens nobody has clicked yet.
    private async Task<(int Count, DateTime? Oldest)> FindUnconfirmedSignupsAsync(DateTime now, CancellationToken ct)
    {
        var scope = SubscriberTokenScope.ConfirmAddress.ToString();

        // One aggregate in the database: the count and the oldest always agree, and no live token
        // gives a null oldest instead of an error.
        var summary = await _dbContext.SubscriberTokens
            .Where(t => t.Scope == scope && t.UsedAtUtc == null && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(t => (DateTime?)t.CreatedAtUtc) })
            .SingleOrDefaultAsync(ct);

        return (summary?.Count ?? 0, summary?.Oldest);
    }

    // A send older than an hour with rows still Pending or Sending, oldest first. At most
    // MaxStuckSends rows: the page lists them for a person to read, and a long outage must not
    // make the health read unbounded.
    private async Task<IReadOnlyList<StuckSendRow>> FindStuckSendsAsync(DateTime now, CancellationToken ct)
    {
        var cutoff = now.AddHours(-1);

        var stuck = await _dbContext.NotificationSends
            .Where(s => s.CompletedAtUtc == null && s.CancelledAtUtc == null && s.CreatedAtUtc < cutoff
                     && s.Recipients.Any(r => r.Status == "Pending" || r.Status == "Sending"))
            .OrderBy(s => s.CreatedAtUtc)
            .Take(MaxStuckSends)
            .Select(s => new StuckSendRow(
                s.Id, s.Subject, s.CreatedAtUtc,
                s.Recipients.Count(r => r.Status == "Pending" || r.Status == "Sending")))
            .ToListAsync(ct);

        return stuck;
    }
}
