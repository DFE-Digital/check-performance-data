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

        // A term that normalises to a full address is tried first as an indexed exact match — the
        // common case (someone pastes an address they were given) never needs the sequential scan
        // below at all.
        List<string> matched;
        if (EmailAddressNormaliser.TryNormalise(trimmed, out var exact))
        {
            matched = await _dbContext.Subscribers
                .Where(s => s.EmailNormalised == exact)
                .Select(s => s.EmailNormalised)
                .Distinct()
                .ToListAsync(cancellationToken);
        }
        else
        {
            matched = [];
        }

        if (matched.Count == 0)
        {
            // Materialised once, not re-executed for the count and again for the page: two
            // sequential scans of the match query cost roughly twice one, and the corpus a search
            // matches is never large enough for holding it in memory to matter.
            matched = await MatchedEmailsAsync(trimmed).Distinct().ToListAsync(cancellationToken);
        }

        matched.Sort(StringComparer.Ordinal);
        var total = matched.Count;

        var safePageSize = Math.Max(1, pageSize);
        var skip = (long)(Math.Max(1, page) - 1) * safePageSize;

        if (skip >= total)
        {
            return new SubscriberSearchPage([], total);
        }

        var pagedEmails = matched.Skip((int)Math.Min(skip, int.MaxValue)).Take(safePageSize).ToList();

        // Everything below is batched across the whole page, not per row: one round trip each for
        // the subscriber rows, the list-membership counts, the page-follow counts and the names,
        // rather than four per result. The first cut of this method did it per row and measured
        // p95 well over budget at 100k subscribers — this is the "fix the query first" D11 asks
        // for before ever reaching for an index.
        var subscribersForPage = await _dbContext.Subscribers
            .Where(s => pagedEmails.Contains(s.EmailNormalised))
            .Select(s => new
            {
                s.Id, s.EmailNormalised, s.SuppressedAtUtc, s.SuppressionReason, s.ConfirmedAtUtc
            })
            .ToListAsync(cancellationToken);

        var idsByEmail = subscribersForPage
            .GroupBy(s => s.EmailNormalised, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToList(), StringComparer.Ordinal);

        var allIds = subscribersForPage.Select(s => s.Id).ToList();

        var listCountsById = await _dbContext.ListSubscriptions
            .Where(m => allIds.Contains(m.SubscriberId))
            .GroupBy(m => m.SubscriberId)
            .Select(g => new { SubscriberId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.SubscriberId, g => g.Count, cancellationToken);

        var pageCountsById = await _dbContext.PageSubscriptions
            .Where(p => allIds.Contains(p.SubscriberId))
            .GroupBy(p => p.SubscriberId)
            .Select(g => new { SubscriberId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.SubscriberId, g => g.Count, cancellationToken);

        var namesById = await _dbContext.ListSubscriptions
            .Where(m => allIds.Contains(m.SubscriberId) && (m.FirstName != null || m.LastName != null))
            .Select(m => new { m.SubscriberId, Name = (m.FirstName + " " + m.LastName).Trim() })
            .ToListAsync(cancellationToken);
        var namesLookup = namesById.ToLookup(n => n.SubscriberId, n => n.Name);

        var rows = new List<SubscriberSearchRow>(pagedEmails.Count);
        foreach (var email in pagedEmails)
        {
            if (!idsByEmail.TryGetValue(email, out var ids) || ids.Count == 0) continue;

            var firstId = ids.Min();
            var listCount = ids.Sum(id => listCountsById.GetValueOrDefault(id));
            var pageCount = ids.Sum(id => pageCountsById.GetValueOrDefault(id));
            var names = ids.SelectMany(id => namesLookup[id]).Distinct(StringComparer.Ordinal).Take(3).ToList();

            var rowsForAddress = subscribersForPage.Where(s => s.EmailNormalised == email).ToList();
            var suppressed = rowsForAddress
                .Where(s => s.SuppressedAtUtc != null)
                .OrderByDescending(s => s.SuppressedAtUtc)
                .FirstOrDefault();

            SubscriberStatus status;
            string? reason = null;
            if (suppressed is not null)
            {
                status = SubscriberStatus.Suppressed;
                reason = suppressed.SuppressionReason;
            }
            else
            {
                status = rowsForAddress.Any(s => s.ConfirmedAtUtc != null)
                    ? SubscriberStatus.CanBeEmailed
                    : SubscriberStatus.Unconfirmed;
            }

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
