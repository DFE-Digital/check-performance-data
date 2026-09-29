using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Finds a subscriber by address or name, and reads everything held about one. A contains search
/// over lower-cased, escaped patterns (see <see cref="EscapeLike"/>) — no trigram extension, which
/// the client's managed Postgres would need allow-listing to install. The corpus this scans is
/// people who subscribed, and a sequential scan over that is milliseconds; <c>SubscriberSearchLatencyTests</c>
/// is the tripwire that would say otherwise.
/// </summary>
public sealed class SubscriberDirectory : ISubscriberDirectory
{
    private const int MinTermLength = 2;
    private const int MaxTermLength = 200;

    private readonly IPortalDbContext _dbContext;

    public SubscriberDirectory(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<SubscriberSearchPage> SearchAsync(
        string? term, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var trimmed = (term ?? string.Empty).Trim();
        if (trimmed.Length < MinTermLength || trimmed.Length > MaxTermLength)
        {
            return new SubscriberSearchPage([], 0);
        }

        var matchedEmails = MatchedEmailsAsync(trimmed);

        var distinct = matchedEmails.Distinct();
        var total = await distinct.CountAsync(cancellationToken);

        var safePageSize = Math.Max(1, pageSize);
        var skip = (long)(Math.Max(1, page) - 1) * safePageSize;

        if (skip >= total)
        {
            return new SubscriberSearchPage([], total);
        }

        var pagedEmails = await distinct
            .OrderBy(e => e)
            .Skip((int)Math.Min(skip, int.MaxValue))
            .Take(safePageSize)
            .ToListAsync(cancellationToken);

        var rows = new List<SubscriberSearchRow>(pagedEmails.Count);
        foreach (var email in pagedEmails)
        {
            var subscribers = await _dbContext.Subscribers
                .Where(s => s.EmailNormalised == email)
                .ToListAsync(cancellationToken);

            if (subscribers.Count == 0) continue;

            var ids = subscribers.Select(s => s.Id).ToList();
            var firstId = ids.OrderBy(i => i).First();

            var listCount = await _dbContext.ListSubscriptions
                .CountAsync(m => ids.Contains(m.SubscriberId), cancellationToken);
            var pageCount = await _dbContext.PageSubscriptions
                .CountAsync(p => ids.Contains(p.SubscriberId), cancellationToken);

            var names = await _dbContext.ListSubscriptions
                .Where(m => ids.Contains(m.SubscriberId) && (m.FirstName != null || m.LastName != null))
                .Select(m => (m.FirstName + " " + m.LastName).Trim())
                .Distinct()
                .Take(3)
                .ToListAsync(cancellationToken);

            var (status, reason) = StatusFor(subscribers);

            rows.Add(new SubscriberSearchRow(firstId, email, names, listCount, pageCount, status, reason));
        }

        return new SubscriberSearchPage(rows, total);
    }

    public async Task<SubscriberPerson?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var email = await _dbContext.Subscribers
            .Where(s => s.Id == id)
            .Select(s => s.EmailNormalised)
            .SingleOrDefaultAsync(cancellationToken);

        if (email is null) return null;

        var subscribers = await _dbContext.Subscribers
            .Where(s => s.EmailNormalised == email)
            .OrderBy(s => s.Id)
            .ToListAsync(cancellationToken);

        var ids = subscribers.Select(s => s.Id).ToList();

        var accounts = subscribers
            .Select(s => new SubscriberAccountRow(
                s.Id, s.UserSub != null, string.Equals(s.Origin, "Blocked", StringComparison.Ordinal),
                s.ConfirmedAtUtc, s.CreatedAtUtc, s.LastSeenAtUtc, s.DisplayName,
                s.OrganisationName, s.Ukprn, s.OrganisationUrn, s.OrganisationLaestab, s.OrganisationTypeId))
            .ToList();

        var lists = await _dbContext.ListSubscriptions
            .Where(m => ids.Contains(m.SubscriberId))
            .Select(m => new SubscriberListRow(m.MailingList.Name, m.FirstName, m.LastName, m.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        // Two queries rather than a navigated join, deliberately: PageNodes carries a soft-delete
        // query filter, and a deleted page must still show here (marked as such) rather than
        // silently vanish from someone's held data — the same reasoning as
        // SubscriptionService.GetPreferencesAsync.
        var pageFollows = await _dbContext.PageSubscriptions
            .Where(p => ids.Contains(p.SubscriberId))
            .Select(p => new { p.PageNodeId, p.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        var followedPageIds = pageFollows.Select(f => f.PageNodeId).ToList();
        var pageNodes = await _dbContext.PageNodes
            .IgnoreQueryFilters()
            .Where(p => followedPageIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, Deleted = p.DeletedDate != null })
            .ToListAsync(cancellationToken);

        var pages = pageFollows
            .Join(pageNodes, f => f.PageNodeId, n => n.Id,
                (f, n) => new SubscriberPageRow(n.Title, n.Id, f.CreatedAtUtc, n.Deleted))
            .ToList();

        var recentEmails = await _dbContext.NotificationSendRecipients
            .Where(r => r.SubscriberId != null && ids.Contains(r.SubscriberId.Value))
            .OrderByDescending(r => r.SentAtUtc ?? r.CreatedAtUtc)
            .Take(20)
            .Select(r => new { r.SentAtUtc, r.NotificationSend.Subject, r.Status, r.DeliveryStatus })
            .ToListAsync(cancellationToken);

        var recentEmailRows = recentEmails
            .Select(r => new SubscriberRecentEmailRow(
                r.SentAtUtc, r.Subject,
                r.Status is "Sent" or "Failed" ? DeliveryOutcomes.Classify(r.Status, r.DeliveryStatus) : null,
                r.Status))
            .ToList();

        var liveTokenCount = await _dbContext.SubscriberTokens
            .CountAsync(t => ids.Contains(t.SubscriberId) && t.RevokedAtUtc == null
                && (t.ExpiresAtUtc == null || t.ExpiresAtUtc > DateTime.UtcNow), cancellationToken);

        var (status, reason) = StatusFor(subscribers);
        var suppressedAtUtc = subscribers
            .Where(s => s.SuppressedAtUtc != null)
            .OrderByDescending(s => s.SuppressedAtUtc)
            .Select(s => (DateTime?)s.SuppressedAtUtc)
            .FirstOrDefault();

        return new SubscriberPerson(
            email, accounts, lists, pages, recentEmailRows, status, reason, suppressedAtUtc, liveTokenCount);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private IQueryable<string> MatchedEmailsAsync(string term)
    {
        var pattern = EscapeLike(term);

        var bySubscriber = _dbContext.Subscribers
            .Where(s =>
                EF.Functions.ILike(s.EmailNormalised, pattern, @"\") ||
                (s.DisplayName != null && EF.Functions.ILike(s.DisplayName, pattern, @"\")))
            .Select(s => s.EmailNormalised);

        var byMembership = _dbContext.ListSubscriptions
            .Where(m =>
                (m.FirstName != null && EF.Functions.ILike(m.FirstName, pattern, @"\")) ||
                (m.LastName != null && EF.Functions.ILike(m.LastName, pattern, @"\")) ||
                (m.FirstName != null && m.LastName != null &&
                    EF.Functions.ILike(m.FirstName + " " + m.LastName, pattern, @"\")))
            .Select(m => m.Subscriber.EmailNormalised);

        return bySubscriber.Union(byMembership);
    }

    // %, _ and \ are LIKE metacharacters; a term containing one must be matched literally, not as
    // a wildcard a member typed by accident (or an admin's paste from a spreadsheet formula) gets
    // to exploit.
    private static string EscapeLike(string term)
    {
        var escaped = term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        return $"%{escaped}%";
    }

    private static (SubscriberStatus Status, string? Reason) StatusFor(IReadOnlyList<Persistence.Entities.Subscriber> rows)
    {
        var suppressed = rows
            .Where(s => s.SuppressedAtUtc != null)
            .OrderByDescending(s => s.SuppressedAtUtc)
            .FirstOrDefault();

        if (suppressed is not null)
        {
            return (SubscriberStatus.Suppressed, suppressed.SuppressionReason);
        }

        var anyConfirmed = rows.Any(s => s.ConfirmedAtUtc != null);
        return anyConfirmed
            ? (SubscriberStatus.CanBeEmailed, null)
            : (SubscriberStatus.Unconfirmed, null);
    }
}
