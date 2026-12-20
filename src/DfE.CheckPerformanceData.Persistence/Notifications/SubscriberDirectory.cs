using System.Data;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Finds a subscriber by address, name or organisation (its name, URN, UKPRN or LAESTAB from DfE
/// Sign-in), and reads everything held about one. A contains search
/// over lower-cased, escaped patterns (see <see cref="EscapeLike"/>) — no trigram extension, which
/// the client's managed Postgres would need allow-listing to install. The corpus this scans is
/// people who subscribed, and a sequential scan over that is milliseconds; <c>SubscriberSearchLatencyTests</c>
/// is the tripwire that would say otherwise.
/// </summary>
public sealed class SubscriberDirectory(
    IPortalDbContext dbContext,
    TimeProvider? clock = null) : ISubscriberDirectory
{
    private const int MinTermLength = 2;
    private const int MaxTermLength = 200;
    private const int RecentEmailCount = 20;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // A term that normalises to a full address is tried first as an indexed exact match. The common
    // case (someone pastes an address they were given) never needs the scan below at all. It falls
    // through to the scan when nothing matched, in case a display name happens to read as an address.
    private async Task<(List<string> Emails, int Total)> MatchAsync(
        string trimmed, bool listEveryone, long skip, int pageSize, CancellationToken cancellationToken)
    {
        if (listEveryone)
        {
            return await QueryPageAsync(AllMatchSql, AllCountSql, null, skip, pageSize, cancellationToken);
        }

        if (EmailAddressNormaliser.TryNormalise(trimmed, out var exact))
        {
            var exactMatch = await QueryPageAsync(ExactMatchSql, ExactCountSql, exact, skip, pageSize, cancellationToken);
            if (exactMatch.Total > 0) return exactMatch;
        }

        return await QueryPageAsync(BroadMatchSql, BroadCountSql, EscapeLike(trimmed), skip, pageSize, cancellationToken);
    }

    public async Task<SubscriberSearchPage> SearchAsync(
        string? term, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var trimmed = (term ?? string.Empty).Trim();
        var listEveryone = trimmed.Length == 0;
        if (!listEveryone && (trimmed.Length < MinTermLength || trimmed.Length > MaxTermLength))
        {
            return new SubscriberSearchPage([], 0);
        }

        var safePageSize = Math.Max(1, pageSize);
        var pageNumber = Math.Max(1, page);
        var paged = await MatchAsync(trimmed, listEveryone, (long)(pageNumber - 1) * safePageSize, safePageSize, cancellationToken);

        // A page beyond the end, such as an old link after people left, shows the last page.
        if (paged.Emails.Count == 0 && paged.Total > 0 && pageNumber > 1)
        {
            pageNumber = AdminListPaging.LastPage(paged.Total, safePageSize);
            paged = await MatchAsync(trimmed, listEveryone, (long)(pageNumber - 1) * safePageSize, safePageSize, cancellationToken);
        }

        var total = paged.Total;
        var pagedEmails = paged.Emails;

        if (pagedEmails.Count == 0)
        {
            return new SubscriberSearchPage([], total, pageNumber);
        }

        // Everything below is batched across the whole page, not per row: one round trip each for
        // the subscriber rows, the list-membership counts, the page-follow counts and the names,
        // rather than four per result.
        var subscribersForPage = await dbContext.Subscribers
            .Where(s => pagedEmails.Contains(s.EmailNormalised))
            .Select(s => new
            {
                s.Id, s.EmailNormalised, s.SuppressedAtUtc, s.SuppressionReason, s.ConfirmedAtUtc,
                s.OrganisationName
            })
            .ToListAsync(cancellationToken);

        var idsByEmail = subscribersForPage
            .GroupBy(s => s.EmailNormalised, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToList(), StringComparer.Ordinal);

        var allIds = subscribersForPage.Select(s => s.Id).ToList();

        var listCountsById = await dbContext.ListSubscriptions
            .Where(m => allIds.Contains(m.SubscriberId))
            .GroupBy(m => m.SubscriberId)
            .Select(g => new { SubscriberId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.SubscriberId, g => g.Count, cancellationToken);

        var pageCountsById = await dbContext.PageSubscriptions
            .Where(p => allIds.Contains(p.SubscriberId))
            .GroupBy(p => p.SubscriberId)
            .Select(g => new { SubscriberId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.SubscriberId, g => g.Count, cancellationToken);

        // Every name held, including names a list keeps after it stops asking for them. This screen
        // shows all the data held about a person, so an admin can answer an access request or erase it.
        var namesById = await dbContext.ListSubscriptions
            .Where(m => allIds.Contains(m.SubscriberId) && (m.FirstName != null || m.LastName != null))
            .Select(m => new { m.SubscriberId, Name = (m.FirstName + " " + m.LastName).Trim() })
            .ToListAsync(cancellationToken);
        var pageNames = await dbContext.PageSubscriptions
            .Where(p => allIds.Contains(p.SubscriberId) && (p.FirstName != null || p.LastName != null))
            .Select(p => new { p.SubscriberId, Name = (p.FirstName + " " + p.LastName).Trim() })
            .ToListAsync(cancellationToken);
        var namesLookup = namesById.Concat(pageNames).ToLookup(n => n.SubscriberId, n => n.Name);

        var rows = new List<SubscriberSearchRow>(pagedEmails.Count);
        foreach (var email in pagedEmails)
        {
            if (!idsByEmail.TryGetValue(email, out var ids) || ids.Count == 0) continue;

            var firstId = ids.Min();
            var listCount = ids.Sum(id => listCountsById.GetValueOrDefault(id));
            var pageCount = ids.Sum(id => pageCountsById.GetValueOrDefault(id));
            var names = ids.SelectMany(id => namesLookup[id]).Distinct(StringComparer.Ordinal).Take(3).ToList();

            var rowsForAddress = subscribersForPage.Where(s => s.EmailNormalised == email).ToList();
            var organisations = rowsForAddress
                .Select(s => s.OrganisationName)
                .OfType<string>()
                .Where(o => o.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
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

            rows.Add(new SubscriberSearchRow(firstId, email, names, listCount, pageCount, status, reason, organisations));
        }

        return new SubscriberSearchPage(rows, total, pageNumber);
    }

    public Task<SubscriberPerson?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetPersonAsync(id, SubscriberPersonPaging.First, cancellationToken);

    public async Task<SubscriberPerson?> GetPersonAsync(
        Guid id, SubscriberPersonPaging paging, CancellationToken cancellationToken = default)
    {
        var email = await dbContext.Subscribers
            .Where(s => s.Id == id)
            .Select(s => s.EmailNormalised)
            .SingleOrDefaultAsync(cancellationToken);

        if (email is null) return null;

        var subscribers = await dbContext.Subscribers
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

        // Ordered by list name. The list id and the row id break a tie, so each row is on one page.
        // The names are shown whatever the list's names setting is now: this page shows all data held.
        // Two subscriber rows that share the address can each be in the same list.
        var lists = await dbContext.ListSubscriptions
            .Where(m => ids.Contains(m.SubscriberId))
            .OrderBy(m => m.MailingList.Name).ThenBy(m => m.MailingListId).ThenBy(m => m.Id)
            .Select(m => new SubscriberListRow(
                m.MailingList.Name, m.FirstName, m.LastName, m.CreatedAtUtc, m.MailingListId, m.MailingList.Key))
            .ToAdminPageAsync(paging.ListsPage, paging.PageSize, cancellationToken);

        // PageNodes has a soft-delete query filter. A deleted page must still show here, marked as
        // such, and not vanish from the data held about someone. So the join ignores the query
        // filters. PageSubscriptions has no query filter of its own. Ordered by page title; the
        // page id and the follow id break a tie, so each row is on one page.
        var pages = await (
                from follow in dbContext.PageSubscriptions
                join node in dbContext.PageNodes.IgnoreQueryFilters() on follow.PageNodeId equals node.Id
                where ids.Contains(follow.SubscriberId)
                orderby node.Title, node.Id, follow.Id
                select new SubscriberPageRow(
                    node.Title, node.Id, follow.CreatedAtUtc, node.DeletedDate != null, follow.FirstName, follow.LastName))
            .ToAdminPageAsync(paging.PagesPage, paging.PageSize, cancellationToken);

        // Every email goes through the email log, so it holds confirmation and test emails that no
        // send record has. The log keeps the address in normalised form, as the subscriber row does.
        var recentEmailRows = (await dbContext.EmailLogEntries
            .Where(e => e.Recipient == email)
            .OrderByDescending(e => e.CreatedAtUtc)
            .Take(RecentEmailCount)
            .Select(e => new { e.Id, e.CreatedAtUtc, e.Subject, e.TemplateKey, e.Outcome, e.ClientReference })
            .ToListAsync(cancellationToken))
            .Select(e => new SubscriberRecentEmailRow(
                e.Id, e.CreatedAtUtc, e.Subject, e.TemplateKey,
                Enum.TryParse<EmailLogOutcome>(e.Outcome, out var outcome) ? outcome : EmailLogOutcome.Failed,
                e.ClientReference))
            .ToList();
        var now = _clock.GetUtcNow().UtcDateTime;
        var liveTokenCount = await dbContext.SubscriberTokens
            .CountAsync(t => ids.Contains(t.SubscriberId) && t.RevokedAtUtc == null
                && (t.ExpiresAtUtc == null || t.ExpiresAtUtc > now), cancellationToken);

        var (status, reason) = StatusFor(subscribers);
        var suppressedAtUtc = subscribers
            .Where(s => s.SuppressedAtUtc != null)
            .OrderByDescending(s => s.SuppressedAtUtc)
            .Select(s => (DateTime?)s.SuppressedAtUtc)
            .FirstOrDefault();

        return new SubscriberPerson(
            email, accounts, lists, pages, recentEmailRows, status, reason, suppressedAtUtc, liveTokenCount);
    }

    public async Task<IReadOnlyDictionary<string, Guid>> FindIdsByAddressesAsync(
        IReadOnlyCollection<string> addresses, CancellationToken cancellationToken = default)
    {
        var wanted = addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
        if (wanted.Count == 0) return new Dictionary<string, Guid>();

        var rows = await dbContext.Subscribers
            .Where(s => wanted.Contains(s.EmailNormalised))
            .OrderBy(s => s.Id)
            .Select(s => new { s.EmailNormalised, s.Id })
            .ToListAsync(cancellationToken);

        // Several rows can share an address; any of them opens the same person page, so the
        // lowest id is the one used.
        return rows.GroupBy(r => r.EmailNormalised).ToDictionary(g => g.Key, g => g.First().Id);
    }


    // ── Internals ───────────────────────────────────────────────────────────

    // The matching addresses, their ordering and the total count all come back from one scan, via
    // count(*) OVER() — a broad term (a two-letter fragment, a whole domain) can match most of the
    // corpus, and a separate count query would scan the match set a second time to get it. COLLATE
    // "C" keeps the ordering byte-wise, matching what the page-detail queries below assume and
    // what the tests compare against.
    private const string ExactCountSql =
        "SELECT count(DISTINCT email_normalised)::int FROM subscribers WHERE email_normalised = @term";

    private const string ExactMatchSql = """
        SELECT email, count(*) OVER()::int AS total FROM (
            SELECT DISTINCT email_normalised AS email FROM subscribers WHERE email_normalised = @term
        ) matched
        ORDER BY email COLLATE "C"
        OFFSET @skip LIMIT @take
        """;

    // No term: every address, one row each.
    private const string AllCountSql = "SELECT count(DISTINCT email_normalised)::int FROM subscribers";

    private const string AllMatchSql = """
        SELECT email, count(*) OVER()::int AS total FROM (
            SELECT DISTINCT email_normalised AS email FROM subscribers
        ) matched
        ORDER BY email COLLATE "C"
        OFFSET @skip LIMIT @take
        """;

    private const string BroadMatchCte = """
        WITH matched AS (
            SELECT email_normalised AS email
            FROM subscribers
            WHERE email_normalised ILIKE @term ESCAPE '\'
               OR (display_name IS NOT NULL AND display_name ILIKE @term ESCAPE '\')
               OR (organisation_name IS NOT NULL AND organisation_name ILIKE @term ESCAPE '\')
               OR (organisation_urn IS NOT NULL AND organisation_urn ILIKE @term ESCAPE '\')
               OR (ukprn IS NOT NULL AND ukprn ILIKE @term ESCAPE '\')
               OR (organisation_laestab IS NOT NULL AND organisation_laestab ILIKE @term ESCAPE '\')
            UNION
            SELECT s.email_normalised
            FROM list_subscriptions m
            JOIN subscribers s ON s.id = m.subscriber_id
            WHERE (m.first_name IS NOT NULL AND m.first_name ILIKE @term ESCAPE '\')
               OR (m.last_name IS NOT NULL AND m.last_name ILIKE @term ESCAPE '\')
               OR (m.first_name IS NOT NULL AND m.last_name IS NOT NULL
                   AND (m.first_name || ' ' || m.last_name) ILIKE @term ESCAPE '\')
            UNION
            SELECT s.email_normalised
            FROM page_subscriptions m
            JOIN subscribers s ON s.id = m.subscriber_id
            WHERE (m.first_name IS NOT NULL AND m.first_name ILIKE @term ESCAPE '\')
               OR (m.last_name IS NOT NULL AND m.last_name ILIKE @term ESCAPE '\')
               OR (m.first_name IS NOT NULL AND m.last_name IS NOT NULL
                   AND (m.first_name || ' ' || m.last_name) ILIKE @term ESCAPE '\')
        )
        """;

    private const string BroadCountSql = BroadMatchCte + "SELECT count(*)::int FROM matched";

    private const string BroadMatchSql = BroadMatchCte + """
        SELECT email, count(*) OVER()::int AS total FROM matched
        ORDER BY email COLLATE "C" OFFSET @skip LIMIT @take
        """;

    private async Task<(List<string> Emails, int Total)> QueryPageAsync(
        string matchSql, string countSql, string? term, long skip, int take, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var opened = false;
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
            opened = true;
        }

        try
        {
            var emails = new List<string>();
            var total = 0;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = matchSql;
                if (term is not null) command.Parameters.Add(new NpgsqlParameter("term", NpgsqlDbType.Text) { Value = term });
                command.Parameters.Add(new NpgsqlParameter("skip", NpgsqlDbType.Bigint) { Value = skip });
                command.Parameters.Add(new NpgsqlParameter("take", NpgsqlDbType.Integer) { Value = take });

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    emails.Add(reader.GetString(0));
                    total = reader.GetInt32(1);
                }
            }

            // count(*) OVER() rides on a data row, so an OFFSET past the last match returns no
            // rows and no count with it. That page is rare (paging past what a search actually
            // found), so only then is a second, cheap count-only scan worth it.
            if (emails.Count == 0 && skip > 0)
            {
                total = await ScalarIntAsync(connection, countSql, term, cancellationToken);
            }

            return (emails, total);
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task<int> ScalarIntAsync(
        NpgsqlConnection connection, string sql, string? term, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (term is not null) command.Parameters.Add(new NpgsqlParameter("term", NpgsqlDbType.Text) { Value = term });
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is int i ? i : 0;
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
