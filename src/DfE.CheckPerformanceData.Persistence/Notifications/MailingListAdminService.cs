using System.Text;
using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Managing mailing lists and getting their membership out.
//
// The service collects lists rather than sending to them, which was the explicit scope. That makes
// the CSV the product rather than a convenience — and makes its safety the main risk here, since
// an export is a file of addresses and organisation names that a person downloads and opens in a
// spreadsheet.
//
// The screen and the export share one filtered, ordered query (Filtered/Ordered below) so they can
// never disagree about which rows a filter selects or what order they come back in.
public sealed class MailingListAdminService(
    IPortalDbContext dbContext,
    TimeProvider? clock = null) : IMailingListAdminService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<IReadOnlyList<MailingListSummary>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var summaries = await SummaryQuery(_clock.GetUtcNow().UtcDateTime).ToListAsync(cancellationToken);

        // Ordinal-ignore-case sort has no SQL translation, so it happens here rather than in the
        // query above.
        return summaries.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<MailingListIndexResult> GetIndexAsync(
        string? query, bool includeClosed, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var summaries = SummaryQuery(_clock.GetUtcNow().UtcDateTime)
            .Where(l => includeClosed || l.IsActive);
        if (term is not null)
        {
            // ILike with the wildcards escaped, so a typed % or _ matches itself.
            var pattern = $"%{term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            summaries = summaries.Where(l => EF.Functions.ILike(l.Name, pattern) || EF.Functions.ILike(l.Key, pattern));
        }

        var items = await summaries
            .OrderBy(l => l.Name.ToLower()).ThenBy(l => l.Key)
            .ToAdminPageAsync(page, pageSize, cancellationToken);
        var unfiltered = await dbContext.MailingLists.CountAsync(cancellationToken);
        return new MailingListIndexResult(items, unfiltered);
    }

    public string ExportFileName(string key) =>
        $"mailing-list-{key}-{_clock.GetUtcNow().UtcDateTime:yyyyMMdd-HHmmss}.csv";

    public Task<MailingListSummary?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        SummaryQuery(_clock.GetUtcNow().UtcDateTime).SingleOrDefaultAsync(l => l.Id == id, cancellationToken);

    public Task<MailingListSummary?> GetByKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        var normalised = MailingListKey.Normalise(key);
        return string.IsNullOrEmpty(normalised)
            ? Task.FromResult<MailingListSummary?>(null)
            : SummaryQuery(_clock.GetUtcNow().UtcDateTime).SingleOrDefaultAsync(l => l.Key == normalised, cancellationToken);
    }

    public IReadOnlyList<TemplateValidationError> ValidateDetails(string? name, string? description) =>
        MailingListDetailsRules.Validate(name, description);

    public async Task<Guid?> CreateAsync(
        string key, string name, string? description, string? userId,
        NameCollection nameCollection = NameCollection.None,
        CancellationToken cancellationToken = default)
    {
        var normalised = MailingListKey.Normalise(key);
        if (string.IsNullOrEmpty(normalised) || string.IsNullOrWhiteSpace(name)) return null;
        if (ValidateDetails(name, description).Count > 0) return null;
        if (MailingListKey.IsReserved(normalised) || normalised.Length > MailingListKey.MaxLength) return null;

        var id = Guid.NewGuid();
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        try
        {
            var created = await dbContext.ExecuteInTransactionAsync(async () =>
            {
                if (ownsTransaction) dbContext.ChangeTracker.Clear();

                // No unique index holds the name, so two creates in two tabs could both see it
                // free. The lock makes the name check and the insert one step for every writer.
                await LockListNamesAsync(cancellationToken);

                // Taken keys are refused rather than silently reusing the existing list: two lists
                // sharing a key would make which one a visitor joined depend on row order.
                // A deleted list still owns its key, so the check looks past the delete filter.
                if (await dbContext.MailingLists.IgnoreQueryFilters().AnyAsync(l => l.Key == normalised, cancellationToken))
                    return false;

                // No two lists share a name, page follower lists included.
                if (await IsNameTakenAsync(name, null, cancellationToken)) return false;

                dbContext.MailingLists.Add(new MailingList
                {
                    Id = id,
                    Key = normalised,
                    Name = name.Trim(),
                    Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                    IsActive = true,
                    NameCollection = nameCollection,
                    CreatedAtUtc = _clock.GetUtcNow().UtcDateTime,
                    CreatedBy = userId
                });
                await dbContext.SaveChangesAsync(cancellationToken);
                return true;
            }, cancellationToken);

            if (!created) return null;
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.UniqueViolation
        })
        {
            // Two simultaneous creates on one key both pass the AnyAsync check above and both
            // insert; the unique index turns the loser into a violation, which reads the same as
            // "key taken" to the caller.
            return null;
        }

        return id;
    }

    private Task LockListNamesAsync(CancellationToken cancellationToken) =>
        ListNameQueries.LockNamesAsync(dbContext, cancellationToken);

    public Task<bool> IsNameTakenAsync(
        string name, Guid? excludeListId = null, CancellationToken cancellationToken = default) =>
        ListNameQueries.IsTakenAsync(dbContext, name, excludeListId, null, cancellationToken);

    public Task<uint> GetRowVersionAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.MailingLists.Where(l => l.Id == id)
            .Select(l => EF.Property<uint>(l, RowVersion.Column)).SingleOrDefaultAsync(cancellationToken);

    public async Task<MailingListUpdateResult> UpdateAsync(
        Guid id, string name, string? description, string? userId,
        NameCollection nameCollection = NameCollection.None,
        uint? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        if (ValidateDetails(name, description).Count > 0) return MailingListUpdateResult.Invalid;

        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            if (ownsTransaction) dbContext.ChangeTracker.Clear();

            // The same lock as CreateAsync, so a rename and a create cannot both take one name.
            await LockListNamesAsync(cancellationToken);
            return await UpdateUnderNameLockAsync(id, name, description, nameCollection, expectedVersion, cancellationToken);
        }, cancellationToken);
    }

    private async Task<MailingListUpdateResult> UpdateUnderNameLockAsync(
        Guid id, string name, string? description, NameCollection nameCollection,
        uint? expectedVersion, CancellationToken cancellationToken)
    {
        var list = await dbContext.MailingLists.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null) return MailingListUpdateResult.NotFound;
        RowVersion.Expect(dbContext, list, expectedVersion);

        // An unchanged name is always kept, so a list that already shares a name can still be saved.
        if (ListNames.Normalise(name) != ListNames.Normalise(list.Name)
            && await IsNameTakenAsync(name, id, cancellationToken))
            return MailingListUpdateResult.NameTaken;

        // The key is deliberately not editable. Widgets on published pages point at it, and
        // renaming it would silently break every one of them.
        list.Name = name.Trim();
        list.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        // Changing this affects only sign-ups from this point on; names already given on existing
        // memberships are untouched, because this call never writes to ListSubscription.
        list.NameCollection = nameCollection;

        await RowVersion.SaveAsync(dbContext, cancellationToken);
        return MailingListUpdateResult.Saved;
    }

    public async Task SetActiveAsync(
        Guid id, bool isActive, string? userId, uint? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        // Loaded and tracked rather than an ExecuteUpdateAsync, so closing or reopening a list goes
        // through the context's own change audit instead of bypassing it.
        var list = await dbContext.MailingLists.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null) return;
        RowVersion.Expect(dbContext, list, expectedVersion);
        if (list.IsActive == isActive) return;

        list.IsActive = isActive;

        // The admin action itself, with who did it, as the delete and the export record theirs.
        // The change audit runs in the same save, so both rows commit together or not at all.
        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "MailingList",
            EntityId = id.ToString(),
            Action = isActive ? "MailingListReopen" : "MailingListClose",
            NewValues = JsonSerializer.Serialize(new { listKey = list.Key, isActive }),
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = userId
        });

        await RowVersion.SaveAsync(dbContext, cancellationToken);
    }

    public async Task DeleteAsync(
        Guid id, string? userId, uint? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared and read inside the delegate, so a retried transaction starts clean.
            dbContext.ChangeTracker.Clear();

            // The row lock comes first. A join or a confirm inserting a membership holds a key-share
            // lock on this row through the foreign key, so the delete waits for it to commit and
            // then removes that membership too, and the count below includes it.
            var locked = await dbContext.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM mailing_lists
                WHERE id = {id} AND deleted_at_utc IS NULL
                FOR UPDATE
                """).ToListAsync(cancellationToken);
            if (locked.Count == 0) return;

            var list = await dbContext.MailingLists.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
            if (list is null) return;

            // Checked under the row lock, before anything is removed, so a list that was renamed or
            // closed since the confirmation page loaded keeps its members.
            if (expectedVersion is { } expected && RowVersion.Of(dbContext, list) != expected)
                throw new ConcurrencyConflictException();

            // The memberships hold names, and nothing sends to a deleted list, so they go with it.
            // The ledger records each one as a list deletion, which the statistics do not count
            // as somebody leaving.
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('cpd.subscription_change_source', {SubscriptionEventSources.ListDeleted}, true)",
                cancellationToken);
            var memberCount = await SubscriptionRemoval.RemoveAsync(dbContext, _ => true, null, id, cancellationToken, clock: _clock);

            list.DeletedAtUtc = _clock.GetUtcNow().UtcDateTime;
            list.DeletedBy = userId;

            // Name, key and how many people were on it. Never an address: the audit row is append-only,
            // and the point is a record of what was hidden, not a second copy of who was on it.
            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "MailingList",
                EntityId = id.ToString(),
                Action = "MailingListDelete",
                NewValues = JsonSerializer.Serialize(new
                {
                    listKey = list.Key,
                    listName = list.Name,
                    memberCount,
                    deletedBy = userId
                }),
                Timestamp = _clock.GetUtcNow().UtcDateTime,
                UserId = userId
            });

            await dbContext.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<MailingListMember>> GetMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default) =>
        await Project(Ordered(Filtered(id, filter))).ToListAsync(cancellationToken);

    public async Task<MailingListMemberPage> GetMembersPageAsync(
        Guid id, MailingListMemberFilter filter, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var ordered = Ordered(Filtered(id, filter));
        var total = await ordered.CountAsync(cancellationToken);

        var safePageSize = Math.Max(1, pageSize);

        // Computed in long so a page number an admin can type straight into the URL — arbitrarily
        // large — can never wrap an int multiplication back round into a small or negative skip that
        // would silently re-serve an earlier page's rows.
        var skip = (long)(Math.Max(1, page) - 1) * safePageSize;
        if (skip >= total)
        {
            return new MailingListMemberPage { Members = [], Total = total };
        }

        var members = await Project(ordered.Skip((int)skip).Take(safePageSize))
            .ToListAsync(cancellationToken);

        return new MailingListMemberPage { Members = members, Total = total };
    }

    public IAsyncEnumerable<MailingListMember> StreamMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default) =>
        Project(Ordered(Filtered(id, filter))).AsAsyncEnumerable();

    public async Task<MailingListFilterOptions> GetFilterOptionsAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var subscribers = dbContext.ListSubscriptions
            .Where(s => s.MailingListId == id)
            .Select(s => s.Subscriber);

        var typeIds = await subscribers
            .Where(s => s.OrganisationTypeId != null)
            .Select(s => s.OrganisationTypeId!)
            .Distinct()
            .ToListAsync(cancellationToken);

        var laestabs = await subscribers
            .Where(s => s.OrganisationLaestab != null)
            .Select(s => s.OrganisationLaestab!)
            .Distinct()
            .ToListAsync(cancellationToken);

        // The local-authority code is the first three digits of the LAESTAB, which is stored
        // digits-only — see Subscriber.OrganisationLaestab.
        var localAuthorities = laestabs
            .Where(l => l.Length >= 3)
            .Select(l => l[..3])
            .Distinct()
            .OrderBy(l => l, StringComparer.Ordinal)
            .ToList();

        return new MailingListFilterOptions
        {
            OrganisationTypeIds = typeIds.OrderBy(t => t, StringComparer.Ordinal).ToList(),
            LocalAuthorities = localAuthorities
        };
    }

    public async Task<byte[]> ExportCsvAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default)
    {
        await using var memoryStream = new MemoryStream();
        await using (var writer = new StreamWriter(memoryStream, new UTF8Encoding(true), leaveOpen: true))
        {
            // A UTF-8 BOM, so Excel reads non-ASCII school names correctly instead of as mojibake.
            await MailingListCsv.WriteAsync(writer, StreamMembersAsync(id, filter, cancellationToken), cancellationToken);
        }

        return memoryStream.ToArray();
    }

    public async Task<int> RecordExportAsync(
        Guid id, MailingListMemberFilter filter, string? userId, CancellationToken cancellationToken = default)
    {
        // Counted and audited before any byte of the file is streamed — "no audit, no export". The
        // trade-off: this is the row count at this moment, and a join or leave in the milliseconds
        // before the stream actually runs could make the file differ from it by one row.
        var count = await Filtered(id, filter).CountAsync(cancellationToken);
        var key = await dbContext.MailingLists
            .Where(l => l.Id == id)
            .Select(l => l.Key)
            .SingleOrDefaultAsync(cancellationToken);

        var payload = JsonSerializer.Serialize(new
        {
            listKey = key,
            filters = new
            {
                status = filter.Status.ToString(),
                // The search term itself is not stored: it is often an address or a name, and this
                // audit row is append-only with no retention. Whether a search narrowed the export
                // is still recorded, so the audit keeps saying what was looked at without holding a
                // second, permanent copy of who was searched for.
                searchApplied = !string.IsNullOrEmpty(filter.Search),
                joinedFrom = filter.JoinedFrom?.ToString("yyyy-MM-dd"),
                joinedTo = filter.JoinedTo?.ToString("yyyy-MM-dd"),
                organisationTypeId = filter.OrganisationTypeId,
                localAuthority = filter.LocalAuthority,
                seenWithinDays = filter.SeenWithinDays
            },
            rowCount = count,
            exportedBy = userId
        });

        // No member data in the payload — the point is a record of who looked, not a second copy of
        // what they saw.
        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "MailingList",
            EntityId = id.ToString(),
            Action = "MailingListExport",
            NewValues = payload,
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = userId
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return count;
    }

    // ── Shared query building ───────────────────────────────────────────────

    private IQueryable<MailingListSummary> SummaryQuery(DateTime now)
    {
        var since7 = now.AddDays(-7);
        var since30 = now.AddDays(-30);

        return dbContext.MailingLists.Select(l => new MailingListSummary
        {
            Id = l.Id,
            Key = l.Key,
            Name = l.Name,
            Description = l.Description,
            IsActive = l.IsActive,
            NameCollection = l.NameCollection,
            CreatedAtUtc = l.CreatedAtUtc,
            Version = EF.Property<uint>(l, RowVersion.Column),
            ActiveMembers = l.Subscriptions.Count(s =>
                s.Subscriber.ConfirmedAtUtc != null
                && !AddressSuppression.SuppressedEmails(dbContext).Contains(s.Subscriber.EmailNormalised)),
            UnconfirmedMembers = l.Subscriptions.Count(s => s.Subscriber.ConfirmedAtUtc == null),
            TotalMembers = l.Subscriptions.Count(),
            JoinedLast7Days = l.Subscriptions.Count(s => s.CreatedAtUtc >= since7),
            JoinedLast30Days = l.Subscriptions.Count(s => s.CreatedAtUtc >= since30)
        });
    }

    private IQueryable<ListSubscription> Filtered(Guid id, MailingListMemberFilter filter)
    {
        var query = dbContext.ListSubscriptions.Where(s => s.MailingListId == id);

        query = filter.Status switch
        {
            MailingListMemberStatus.Mailable => query.Where(s =>
                s.Subscriber.ConfirmedAtUtc != null
                && !AddressSuppression.SuppressedEmails(dbContext).Contains(s.Subscriber.EmailNormalised)),
            MailingListMemberStatus.Unconfirmed => query.Where(s => s.Subscriber.ConfirmedAtUtc == null),
            MailingListMemberStatus.Suppressed => query.Where(s =>
                AddressSuppression.SuppressedEmails(dbContext).Contains(s.Subscriber.EmailNormalised)),
            MailingListMemberStatus.All => query,
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLowerInvariant();
            query = query.Where(s =>
                s.Subscriber.EmailNormalised.Contains(term) ||
                (s.Subscriber.OrganisationName != null &&
                 s.Subscriber.OrganisationName.ToLower().Contains(term)) ||
                // Names are searched only where they are shown (see Project).
                (s.MailingList.NameCollection != NameCollection.None
                 && ((s.FirstName != null && s.FirstName.ToLower().Contains(term)) ||
                     (s.LastName != null && s.LastName.ToLower().Contains(term)))));
        }

        if (filter.JoinedFrom is { } from)
        {
            var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            query = query.Where(s => s.CreatedAtUtc >= fromUtc);
        }

        if (filter.JoinedTo is { } to && to < DateOnly.MaxValue)
        {
            // Exclusive upper bound one day past the requested day, so "to" is inclusive of the
            // whole of that UTC day. Guarded against DateOnly.MaxValue, whose AddDays(1) throws —
            // the query filter simply carries no upper bound in that case, which is the same result
            // as an unbounded "to" would give.
            var toExclusiveUtc = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            query = query.Where(s => s.CreatedAtUtc < toExclusiveUtc);
        }

        if (!string.IsNullOrWhiteSpace(filter.OrganisationTypeId))
        {
            query = query.Where(s => s.Subscriber.OrganisationTypeId == filter.OrganisationTypeId);
        }

        if (!string.IsNullOrWhiteSpace(filter.LocalAuthority))
        {
            var prefix = filter.LocalAuthority;
            query = query.Where(s =>
                s.Subscriber.OrganisationLaestab != null && s.Subscriber.OrganisationLaestab.StartsWith(prefix));
        }

        if (filter.SeenWithinDays is { } days)
        {
            var since = _clock.GetUtcNow().UtcDateTime.AddDays(-days);
            query = query.Where(s => s.Subscriber.LastSeenAtUtc != null && s.Subscriber.LastSeenAtUtc >= since);
        }

        return query;
    }

    // Newest joiner first, with a stable tie-break: a page boundary must never move under two
    // members who joined at the exact same instant.
    private static IQueryable<ListSubscription> Ordered(IQueryable<ListSubscription> query) =>
        query.OrderByDescending(s => s.CreatedAtUtc).ThenBy(s => s.Id);

    private IQueryable<MailingListMember> Project(IQueryable<ListSubscription> query) =>
        query.Select(s => new MailingListMember
        {
            SubscriberId = s.SubscriberId,
            Email = s.Subscriber.EmailNormalised,
            // A list that collects no names shows none: not names typed while it still asked for
            // them, and not the name from DfE Sign-in. The rows keep them, so they show again if
            // the list asks for names later.
            FirstName = s.MailingList.NameCollection == NameCollection.None ? null : s.FirstName,
            LastName = s.MailingList.NameCollection == NameCollection.None ? null : s.LastName,
            DisplayName = s.MailingList.NameCollection == NameCollection.None ? null : s.Subscriber.DisplayName,
            OrganisationName = s.Subscriber.OrganisationName,
            Ukprn = s.Subscriber.Ukprn,
            OrganisationUrn = s.Subscriber.OrganisationUrn,
            Laestab = s.Subscriber.OrganisationLaestab,
            OrganisationTypeId = s.Subscriber.OrganisationTypeId,
            JoinedAtUtc = s.CreatedAtUtc,
            LastSeenAtUtc = s.Subscriber.LastSeenAtUtc,
            Confirmed = s.Subscriber.ConfirmedAtUtc != null,
            Suppressed = AddressSuppression.SuppressedEmails(dbContext).Contains(s.Subscriber.EmailNormalised),
            // A deleted page keeps its path, so the filter is off: the row still says where the
            // person joined from.
            SourcePagePath = dbContext.PageNodes.IgnoreQueryFilters()
                .Where(n => n.Id == s.SourcePageNodeId)
                .Select(n => "/" + n.Path)
                .FirstOrDefault()
        });
}
