using DfE.CheckPerformanceData.Application.Common;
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
public sealed class NotificationSendHistory(
    IPortalDbContext dbContext) : INotificationSendHistory
{

    public async Task<NotificationSendPage> ListAsync(
        int page, int pageSize, Guid? pageNodeId = null, CancellationToken ct = default)
    {
        var sends = pageNodeId is { } filterId
            ? dbContext.NotificationSends.Where(s => s.PageNodeId == filterId)
            : dbContext.NotificationSends;

        var total = await sends.CountAsync(ct);

        var headers = await sends
            .OrderByDescending(s => s.CreatedAtUtc).ThenByDescending(s => s.Id)
            .Skip(PageOffset.Skip(page, pageSize)).Take(pageSize)
            .Select(HeaderProjection)
            .ToListAsync(ct);

        var summaries = await BuildSummariesAsync(headers, ct);
        return new NotificationSendPage(summaries, total);
    }

    public async Task<IReadOnlyList<NotificationSendPageOption>> ListPagesWithSendsAsync(
        CancellationToken ct = default)
    {
        var rows = await dbContext.PageNodes.IgnoreQueryFilters()
            .Where(p => dbContext.NotificationSends.Any(s => s.PageNodeId == p.Id))
            .Select(p => new { p.Id, p.Title, Deleted = p.DeletedDate != null })
            .ToListAsync(ct);

        return rows
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id)
            .Select(r => new NotificationSendPageOption(r.Id, r.Title, r.Deleted))
            .ToList();
    }

    public async Task<NotificationSendSummary?> GetAsync(Guid sendId, CancellationToken ct = default)
    {
        var header = await dbContext.NotificationSends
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
        var query = dbContext.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId);

        query = filter switch
        {
            RecipientStateFilter.Failed => query.Where(r => r.Status == "Failed"),
            // A held row goes in a summary email later, so it is not "not sent".
            RecipientStateFilter.NotSent => query.Where(r =>
                r.Status == "Skipped" && r.SkipReason != NotificationRecipientStates.HeldForDigest),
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
            .Skip(PageOffset.Skip(page, pageSize)).Take(pageSize)
            .Select(r => new
            {
                r.Id,
                // The address the email went to; a row not yet claimed has none, so the current one shows.
                Email = r.SubscriberId != null ? (r.SentToEmail ?? r.Subscriber!.EmailNormalised) : null,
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
            MailingListId = s.MailingListId,
            EmailTemplateVersionId = s.EmailTemplateVersionId,
            RuleKey = s.RuleKey,
            CreatedBy = s.CreatedBy,
            RecipientCount = s.RecipientCount,
            CancelledAtUtc = s.CancelledAtUtc,
            CancelledBy = s.CancelledBy,
            RecipientsPurgedAtUtc = s.RecipientsPurgedAtUtc
        };

    private async Task<IReadOnlyList<NotificationSendSummary>> BuildSummariesAsync(
        IReadOnlyList<HeaderRow> headers, CancellationToken ct)
    {
        if (headers.Count == 0) return [];

        var sendIds = headers.Select(h => h.Id).ToList();

        var countRows = await dbContext.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId))
            .GroupBy(r => new
            {
                r.NotificationSendId, r.Status, r.DeliveryStatus, r.SkipReason,
                // A Pending row with a reference may already be at Notify.
                Uncertain = r.UnconfirmedClientReference != null
            })
            .Select(g => new
            {
                g.Key.NotificationSendId, g.Key.Status, g.Key.DeliveryStatus, g.Key.SkipReason, g.Key.Uncertain,
                Count = g.Count()
            })
            .ToListAsync(ct);
        var heldWaiting = await HeldChangesWaiting.CountBySendAsync(dbContext, sendIds, ct);

        var versionIds = headers.Where(h => h.EmailTemplateVersionId is not null)
            .Select(h => h.EmailTemplateVersionId!.Value).Distinct().ToList();
        var versions = versionIds.Count == 0
            ? []
            : await dbContext.EmailTemplateVersions
                .Where(v => versionIds.Contains(v.Id))
                .Select(v => new { v.Id, v.EmailTemplateId, v.VersionId, v.EmailTemplate.Name })
                .ToListAsync(ct);

        var pageIds = headers.Where(h => h.PageNodeId is not null)
            .Select(h => h.PageNodeId!.Value).Distinct().ToList();
        var pages = pageIds.Count == 0
            ? []
            : await dbContext.PageNodes.IgnoreQueryFilters()
                .Where(p => pageIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Title, p.Path, Deleted = p.DeletedDate != null })
                .ToListAsync(ct);

        var listIds = headers.Where(h => h.MailingListId is not null)
            .Select(h => h.MailingListId!.Value).Distinct().ToList();
        // A deleted list is hidden by a query filter, but its welcome sends still name it.
        var lists = listIds.Count == 0
            ? []
            : await dbContext.MailingLists.IgnoreQueryFilters()
                .Where(l => listIds.Contains(l.Id))
                .Select(l => new { l.Id, l.Name })
                .ToListAsync(ct);

        var ruleKeys = headers.Where(h => h.RuleKey is not null).Select(h => h.RuleKey!).Distinct().ToList();
        var rules = ruleKeys.Count == 0
            ? []
            : await dbContext.NotificationRules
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
            var held = forSend
                .Where(c => c.Status == "Skipped" && c.SkipReason == NotificationRecipientStates.HeldForDigest)
                .Sum(c => c.Count);

            var delivery = DeliveryBreakdown.From(forSend
                .Where(c => c.Status is "Sent" or "Failed")
                .Select(c => (DeliveryOutcomes.Classify(c.Status, c.DeliveryStatus), c.Count)));

            var counts = new NotificationSendCounts(
                Waiting: forSend.Where(c => c.Status == "Pending" && !c.Uncertain).Sum(c => c.Count),
                InFlight: CountOf("Sending")
                    + forSend.Where(c => c.Status == "Pending" && c.Uncertain).Sum(c => c.Count),
                Sent: CountOf("Sent"), Failed: CountOf("Failed"),
                // A duplicate-address row was never a candidate to send — it is recorded so the
                // audit shows the address was seen, not because the drain had anything left to do
                // with it — so it is not part of what "processed" or "not sent" mean here.
                Skipped: CountOf("Skipped") - duplicates - held,
                Duplicates: duplicates,
                Delivery: delivery,
                Held: held,
                HeldWaiting: heldWaiting.GetValueOrDefault(header.Id));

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
                MailingListId = header.MailingListId,
                MailingListName = header.MailingListId is { } lId ? lists.SingleOrDefault(l => l.Id == lId)?.Name : null,
                PageDeleted = header.PageNodeId is not null && (page is null || page.Deleted),
                // The template's own id, so the drill-in's link resolves the admin template route —
                // that route is keyed on the template, not on any one of its versions.
                TemplateId = version?.EmailTemplateId,
                TemplateName = version?.Name,
                TemplateVersion = version?.VersionId,
                RuleKey = header.RuleKey,
                RuleName = rule?.Name,
                SentBy = RecipientMask.MaskIdentity(header.CreatedBy),
                RecipientCount = header.RecipientCount,
                Counts = counts,
                StoppedAtUtc = header.CancelledAtUtc,
                StoppedBy = RecipientMask.MaskIdentity(header.CancelledBy),
                RecipientsPurgedAtUtc = header.RecipientsPurgedAtUtc
            });
        }

        return result;
    }

    private sealed class HeaderRow
    {
        public Guid Id { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public Guid? PageNodeId { get; set; }
        public Guid? MailingListId { get; set; }
        public Guid? EmailTemplateVersionId { get; set; }
        public string? RuleKey { get; set; }
        public string? CreatedBy { get; set; }
        public int RecipientCount { get; set; }
        public DateTime? CancelledAtUtc { get; set; }
        public string? CancelledBy { get; set; }
        public DateTime? RecipientsPurgedAtUtc { get; set; }
    }
}
