using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Notify;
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
        var templateDrafts = await FindTemplateDraftsAsync(ct);
        var suppressed = await AddressSuppression.SuppressedEmails(_dbContext).CountAsync(ct);
        var (sharedCount, sharedMasked) = await FindSharedAddressesAsync(ct);
        var (unconfirmedCount, oldestUnconfirmed) = await FindUnconfirmedSignupsAsync(now, ct);
        var stuckSends = await FindStuckSendsAsync(now, ct);
        var sendingHeld = _notifyRuntime is not null
            && (await _notifyRuntime.GetStateAsync(ct)).Outbox == OutboxBehaviour.Hold;

        return new NotificationHealthReport(
            widgets, templateDrafts, suppressed, sharedCount, sharedMasked,
            unconfirmedCount, oldestUnconfirmed, stuckSends, sendingHeld);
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

    // A template whose highest version is unpublished (matches CurrentDraftAsync's own rule:
    // the highest version, only if it is not the published one).
    private Task<List<TemplateDraftRow>> FindTemplateDraftsAsync(CancellationToken ct) =>
        _dbContext.EmailTemplates
            .Select(t => new
            {
                t.Key,
                t.Name,
                MaxVersion = t.Versions.Max(v => (int?)v.VersionId) ?? 0,
                PublishedVersion = t.Versions.Where(v => v.IsPublished).Max(v => (int?)v.VersionId)
            })
            .Where(x => x.MaxVersion > (x.PublishedVersion ?? 0))
            .Select(x => new TemplateDraftRow(x.Key, x.Name, x.MaxVersion, x.PublishedVersion))
            .ToListAsync(ct);

    // One address held by more than one signed-in account.
    private async Task<(int Count, IReadOnlyList<string> Masked)> FindSharedAddressesAsync(CancellationToken ct)
    {
        var shared = await _dbContext.Subscribers
            .Where(s => s.UserSub != null)
            .GroupBy(s => s.EmailNormalised)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToListAsync(ct);

        return (shared.Count, shared.Take(10).Select(RecipientMask.Mask).ToList());
    }

    // Live confirm-address tokens nobody has clicked yet.
    private async Task<(int Count, DateTime? Oldest)> FindUnconfirmedSignupsAsync(DateTime now, CancellationToken ct)
    {
        var scope = SubscriberTokenScope.ConfirmAddress.ToString();

        var created = await _dbContext.SubscriberTokens
            .Where(t => t.Scope == scope && t.UsedAtUtc == null && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .Select(t => t.CreatedAtUtc)
            .ToListAsync(ct);

        return (created.Count, created.Count == 0 ? null : created.Min());
    }

    // A send older than an hour with rows still Pending or Sending.
    private async Task<IReadOnlyList<StuckSendRow>> FindStuckSendsAsync(DateTime now, CancellationToken ct)
    {
        var cutoff = now.AddHours(-1);

        var stuck = await _dbContext.NotificationSends
            .Where(s => s.CompletedAtUtc == null && s.CancelledAtUtc == null && s.CreatedAtUtc < cutoff
                     && s.Recipients.Any(r => r.Status == "Pending" || r.Status == "Sending"))
            .Select(s => new StuckSendRow(
                s.Id, s.Subject, s.CreatedAtUtc,
                s.Recipients.Count(r => r.Status == "Pending" || r.Status == "Sending")))
            .ToListAsync(ct);

        return stuck;
    }
}
