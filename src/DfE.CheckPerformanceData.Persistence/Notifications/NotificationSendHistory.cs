using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Reads the send history. One query shape for the index and the drill-in — both call
/// <see cref="BuildSummariesAsync"/> — so the two screens read exactly the same counts and the same
/// delivery classification.
/// </summary>
public sealed class NotificationSendHistory : INotificationSendHistory
{
    private readonly IPortalDbContext _dbContext;

    public NotificationSendHistory(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<NotificationSendPage> ListAsync(
        int page, int pageSize, Guid? pageNodeId = null, CancellationToken ct = default)
    {
        var sends = pageNodeId is { } filterId
            ? _dbContext.NotificationSends.Where(s => s.PageNodeId == filterId)
            : _dbContext.NotificationSends;

        var total = await sends.CountAsync(ct);

        var headers = await sends
            .OrderByDescending(s => s.CreatedAtUtc).ThenByDescending(s => s.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(HeaderProjection)
            .ToListAsync(ct);

        var summaries = await BuildSummariesAsync(headers, ct);
        return new NotificationSendPage(summaries, total);
    }

    public async Task<IReadOnlyList<NotificationSendPageOption>> ListPagesWithSendsAsync(
        CancellationToken ct = default)
    {
        var rows = await _dbContext.PageNodes.IgnoreQueryFilters()
            .Where(p => _dbContext.NotificationSends.Any(s => s.PageNodeId == p.Id))
            .Select(p => new { p.Id, p.Title, Deleted = p.DeletedDate != null })
            .ToListAsync(ct);

        return rows
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id)
            .Select(r => new NotificationSendPageOption(r.Id, r.Title, r.Deleted))
            .ToList();
    }

    public async Task<NotificationSendSummary?> GetAsync(Guid sendId, CancellationToken ct = default)
    {
        var header = await _dbContext.NotificationSends
            .Where(s => s.Id == sendId)
            .Select(HeaderProjection)
            .SingleOrDefaultAsync(ct);

        if (header is null) return null;

        var summaries = await BuildSummariesAsync([header], ct);
        return summaries.Single();
    }

    public async Task<NotificationRecipientPage> GetRecipientsAsync(
        Guid sendId, RecipientStateFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _dbContext.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId);

        query = filter switch
        {
            RecipientStateFilter.Failed => query.Where(r => r.Status == "Failed"),
            RecipientStateFilter.NotSent => query.Where(r => r.Status == "Skipped"),
            RecipientStateFilter.Waiting => query.Where(r => r.Status == "Pending" || r.Status == "Sending"),
            RecipientStateFilter.Sent => query.Where(r => r.Status == "Sent"),
            _ => query
        };

        var total = await query.CountAsync(ct);

        var rows = await query
            // Failures first, then in flight, then waiting, then not sent, then sent — the shape
            // this screen exists for is "what needs attention", and that puts the answer at the top
            // without needing the filter.
            .OrderBy(r => r.Status == "Failed" ? 0
                : r.Status == "Sending" ? 1
                : r.Status == "Pending" ? 2
                : r.Status == "Skipped" ? 3
                : 4)
            .ThenBy(r => r.CreatedAtUtc).ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new
            {
                r.Id,
                Email = r.Subscriber != null ? r.Subscriber.EmailNormalised : null,
                r.Status,
                r.SkipReason,
                r.DeliveryStatus,
                r.Attempts,
                r.LastError,
                r.SentAtUtc,
                r.NextAttemptAtUtc
            })
            .ToListAsync(ct);

        var mapped = rows
            .Select(r => new NotificationRecipientRow(
                r.Id,
                r.Email is null ? "Address erased" : RecipientMask.Mask(r.Email),
                r.Status,
                r.SkipReason,
                r.Status is "Sent" or "Failed" ? DeliveryOutcomes.Classify(r.Status, r.DeliveryStatus) : null,
                r.Attempts,
                SendErrorText.Redact(r.LastError),
                r.SentAtUtc,
                r.NextAttemptAtUtc))
            .ToList();

        return new NotificationRecipientPage(mapped, total);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private static readonly System.Linq.Expressions.Expression<Func<Entities.NotificationSend, HeaderRow>>
        HeaderProjection = s => new HeaderRow
        {
            Id = s.Id,
            CreatedAtUtc = s.CreatedAtUtc,
            CompletedAtUtc = s.CompletedAtUtc,
            Subject = s.Subject,
            Kind = s.Kind,
            PageNodeId = s.PageNodeId,
            EmailTemplateVersionId = s.EmailTemplateVersionId,
            RuleKey = s.RuleKey,
            CreatedBy = s.CreatedBy,
            RecipientCount = s.RecipientCount,
            CancelledAtUtc = s.CancelledAtUtc,
            CancelledBy = s.CancelledBy
        };

    private async Task<IReadOnlyList<NotificationSendSummary>> BuildSummariesAsync(
        IReadOnlyList<HeaderRow> headers, CancellationToken ct)
    {
        if (headers.Count == 0) return [];

        var sendIds = headers.Select(h => h.Id).ToList();

        var countRows = await _dbContext.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId))
            .GroupBy(r => new { r.NotificationSendId, r.Status, r.DeliveryStatus, r.SkipReason })
            .Select(g => new
            {
                g.Key.NotificationSendId, g.Key.Status, g.Key.DeliveryStatus, g.Key.SkipReason,
                Count = g.Count()
            })
            .ToListAsync(ct);

        var versionIds = headers.Where(h => h.EmailTemplateVersionId is not null)
            .Select(h => h.EmailTemplateVersionId!.Value).Distinct().ToList();
        var versions = versionIds.Count == 0
            ? []
            : await _dbContext.EmailTemplateVersions
                .Where(v => versionIds.Contains(v.Id))
                .Select(v => new { v.Id, v.EmailTemplateId, v.VersionId, v.EmailTemplate.Name })
                .ToListAsync(ct);

        var pageIds = headers.Where(h => h.PageNodeId is not null)
            .Select(h => h.PageNodeId!.Value).Distinct().ToList();
        var pages = pageIds.Count == 0
            ? []
            : await _dbContext.PageNodes.IgnoreQueryFilters()
                .Where(p => pageIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Title, p.Path, Deleted = p.DeletedDate != null })
                .ToListAsync(ct);

        var ruleKeys = headers.Where(h => h.RuleKey is not null).Select(h => h.RuleKey!).Distinct().ToList();
        var rules = ruleKeys.Count == 0
            ? []
            : await _dbContext.NotificationRules
                .Where(r => ruleKeys.Contains(r.Key))
                .Select(r => new { r.Key, r.Name })
                .ToListAsync(ct);

        var result = new List<NotificationSendSummary>(headers.Count);

        foreach (var header in headers)
        {
            var forSend = countRows.Where(c => c.NotificationSendId == header.Id).ToList();
            int CountOf(string status) => forSend.Where(c => c.Status == status).Sum(c => c.Count);
            var duplicates = forSend
                .Where(c => c.Status == "Skipped" && c.SkipReason == "DuplicateAddress")
                .Sum(c => c.Count);

            var delivery = DeliveryBreakdown.From(forSend
                .Where(c => c.Status is "Sent" or "Failed")
                .Select(c => (DeliveryOutcomes.Classify(c.Status, c.DeliveryStatus), c.Count)));

            var counts = new NotificationSendCounts(
                Waiting: CountOf("Pending"), InFlight: CountOf("Sending"),
                Sent: CountOf("Sent"), Failed: CountOf("Failed"),
                // A duplicate-address row was never a candidate to send — it is recorded so the
                // audit shows the address was seen, not because the drain had anything left to do
                // with it — so it is not part of what "processed" or "not sent" mean here.
                Skipped: CountOf("Skipped") - duplicates,
                Duplicates: duplicates,
                Delivery: delivery);

            var version = header.EmailTemplateVersionId is { } vId
                ? versions.SingleOrDefault(v => v.Id == vId) : null;
            var page = header.PageNodeId is { } pId ? pages.SingleOrDefault(p => p.Id == pId) : null;
            var rule = header.RuleKey is { } key ? rules.SingleOrDefault(r => r.Key == key) : null;

            result.Add(new NotificationSendSummary
            {
                Id = header.Id,
                QueuedAtUtc = header.CreatedAtUtc,
                FinishedAtUtc = header.CompletedAtUtc,
                Subject = header.Subject,
                Kind = header.Kind,
                PageNodeId = header.PageNodeId,
                PageTitle = page?.Title,
                PagePath = page?.Path,
                PageDeleted = header.PageNodeId is not null && (page is null || page.Deleted),
                // The template's own id, so the drill-in's link resolves the admin template route —
                // that route is keyed on the template, not on any one of its versions.
                TemplateId = version?.EmailTemplateId,
                TemplateName = version?.Name,
                TemplateVersion = version?.VersionId,
                RuleKey = header.RuleKey,
                RuleName = rule?.Name,
                SentBy = MaskIdentity(header.CreatedBy),
                RecipientCount = header.RecipientCount,
                Counts = counts,
                StoppedAtUtc = header.CancelledAtUtc,
                StoppedBy = MaskIdentity(header.CancelledBy)
            });
        }

        return result;
    }

    // Masks the identity string when it looks like an address; a display name or opaque subject id
    // is shown as it is, because there is nothing there to protect.
    private static string? MaskIdentity(string? value) =>
        value is not null && value.Contains('@') ? RecipientMask.Mask(value.Trim().ToLowerInvariant()) : value;

    private sealed class HeaderRow
    {
        public Guid Id { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public Guid? PageNodeId { get; set; }
        public Guid? EmailTemplateVersionId { get; set; }
        public string? RuleKey { get; set; }
        public string? CreatedBy { get; set; }
        public int RecipientCount { get; set; }
        public DateTime? CancelledAtUtc { get; set; }
        public string? CancelledBy { get; set; }
    }
}
