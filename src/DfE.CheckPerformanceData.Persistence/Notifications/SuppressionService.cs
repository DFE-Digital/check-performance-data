using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The admin-facing half of suppression: reviewing what DeliveryStatusReconciler suppressed
// automatically, and lifting it. Lifting is a human decision, address-wide and audited exactly the
// same way the automatic suppression is — one AuditEntry per affected row, no address in it.
public sealed class SuppressionService : ISuppressionService
{
    private readonly IPortalDbContext _dbContext;
    private readonly TimeProvider _clock;

    public SuppressionService(IPortalDbContext dbContext, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _clock = clock ?? TimeProvider.System;
    }

    // Address-level, matching the statistics dashboard tile and the mailing-list admin screens —
    // an address held across more than one subscriber row must not be counted twice.
    public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        AddressSuppression.SuppressedEmails(_dbContext).CountAsync(cancellationToken);

    // Row-level: used only to page the admin list below, which lists rows and must stay reachable
    // to the last one even when several addresses are shared across more than one row.
    public Task<int> CountRowsAsync(CancellationToken cancellationToken = default) =>
        _dbContext.Subscribers.CountAsync(s => s.SuppressedAtUtc != null, cancellationToken);

    public async Task<IReadOnlyList<SuppressedSubscriber>> ListAsync(
        int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var skip = PageOffset.Skip(page, pageSize);

        return await _dbContext.Subscribers
            .Where(s => s.SuppressedAtUtc != null)
            .OrderByDescending(s => s.SuppressedAtUtc)
            .Skip(skip)
            .Take(pageSize)
            .Select(s => new SuppressedSubscriber(
                s.Id, s.EmailNormalised, s.SuppressionReason ?? string.Empty, s.SuppressedAtUtc!.Value,
                s.UserSub != null, s.SuppressionClearedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public Task<SuppressedSubscriber?> GetAsync(Guid subscriberId, CancellationToken cancellationToken = default) =>
        _dbContext.Subscribers
            .Where(s => s.Id == subscriberId && s.SuppressedAtUtc != null)
            .Select(s => new SuppressedSubscriber(
                s.Id, s.EmailNormalised, s.SuppressionReason ?? string.Empty, s.SuppressedAtUtc!.Value,
                s.UserSub != null, s.SuppressionClearedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<UnsuppressResult> UnsuppressAsync(
        Guid subscriberId, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default) =>
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault.
            // Without clearing, a prior attempt's AuditEntry objects would still be tracked as
            // Added, and the retry's own Add calls would save a second set alongside them.
            _dbContext.ChangeTracker.Clear();

            // By id alone, not requiring this row itself to be suppressed: the person page is
            // routed by the address's lowest id, which need not be the row a bounce landed on, so
            // requiring it here would leave "turn emails back on" silently doing nothing whenever
            // they differ.
            var email = await _dbContext.Subscribers
                .Where(s => s.Id == subscriberId)
                .Select(s => s.EmailNormalised)
                .SingleOrDefaultAsync(cancellationToken);

            if (email is null) return new UnsuppressResult(UnsuppressOutcome.NothingToLift, null);

            if (!MatchesExpected(email, expectedEmail))
            {
                return new UnsuppressResult(UnsuppressOutcome.AddressChanged, email);
            }

            // Locked and snapshotted in one statement, inside the transaction: a second admin
            // lifting the same address, or the reconciler suppressing another row for it, is
            // resolved by Postgres's own row locking rather than a race between separate
            // autocommitted reads, updates and audit writes. Every row for the address is locked,
            // in id order, not just the ones currently suppressed — a row the reconciler suppresses
            // between this lock and the update below must wait for this transaction to finish
            // first, rather than being picked up by the update's own (separately re-evaluated)
            // WHERE clause with no lock and no audit of its own. Whichever call gets here first
            // holds every row for the address until it commits; the other blocks here, and once
            // unblocked sees the rows this call already cleared and finds nothing left to lift.
            var rows = await _dbContext.Database
                .SqlQuery<SuppressedRow>($"""
                    SELECT id AS "Id", origin AS "Origin", suppression_reason AS "SuppressionReason",
                           suppressed_at_utc AS "SuppressedAtUtc"
                    FROM subscribers
                    WHERE email_normalised = {email}
                    ORDER BY id
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            // The row must still be on the address once locked; if it moved, what the operator saw
            // is stale.
            if (rows.All(r => r.Id != subscriberId))
            {
                return new UnsuppressResult(UnsuppressOutcome.AddressChanged, email);
            }

            // A "Blocked" row is left by an erasure request that chose to keep the address blocked
            // rather than forgotten — the person explicitly asked never to be contacted again.
            // Lifting suppression here would silently undo that request; the only way back is to
            // erase the address, not to click "turn back on".
            if (rows.Any(r => r.Origin == "Blocked"))
            {
                return new UnsuppressResult(UnsuppressOutcome.RefusedBlocked, email);
            }

            var suppressedRows = rows.Where(r => r.SuppressedAtUtc is not null).ToList();
            if (suppressedRows.Count == 0) return new UnsuppressResult(UnsuppressOutcome.NothingToLift, email);

            var now = _clock.GetUtcNow().UtcDateTime;
            var ids = suppressedRows.Select(r => r.Id).ToList();

            // Updated by the exact ids this transaction locked and snapshotted above, not by
            // re-evaluating the address predicate against whatever is committed by the time this
            // statement runs — re-evaluating could match a row that was locked above but only
            // became suppressed after the snapshot was taken, and neither update it nor audit it.
            await _dbContext.Subscribers
                .Where(s => ids.Contains(s.Id) && s.SuppressedAtUtc != null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.SuppressedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.SuppressionReason, (string?)null)
                    .SetProperty(s => s.SuppressionClearedAtUtc, now), cancellationToken);

            foreach (var row in suppressedRows)
            {
                _dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Subscriber",
                    EntityId = row.Id.ToString(),
                    Action = "Unsuppress",
                    OldValues = JsonSerializer.Serialize(new { reason = row.SuppressionReason, suppressedAtUtc = row.SuppressedAtUtc }),
                    Timestamp = now,
                    UserId = userId
                });
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            return new UnsuppressResult(UnsuppressOutcome.Lifted, email);
        }, cancellationToken);

    private static bool MatchesExpected(string email, string? expectedEmail) =>
        expectedEmail is null || string.Equals(email, expectedEmail, StringComparison.OrdinalIgnoreCase);

    public async Task<SuppressOutcome> SuppressAsync(
        Guid subscriberId, string? userId, string? expectedEmail = null,
        CancellationToken cancellationToken = default) =>
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            _dbContext.ChangeTracker.Clear();

            var email = await _dbContext.Subscribers
                .Where(s => s.Id == subscriberId)
                .Select(s => s.EmailNormalised)
                .SingleOrDefaultAsync(cancellationToken);

            if (email is null) return SuppressOutcome.NothingToDo;

            if (!MatchesExpected(email, expectedEmail)) return SuppressOutcome.AddressChanged;

            // Same writer, same lock order, as UnsuppressAsync's lift above and the reconciler's
            // own automatic suppression — every row on the address, in id order.
            var suppressed = await AddressSuppressionWriter.SuppressAsync(
                _dbContext, email, SuppressionReasons.Manual,
                AddressSuppressionWriter.Payload(new { reason = SuppressionReasons.Manual }),
                userId, _clock.GetUtcNow().UtcDateTime, cancellationToken);

            return suppressed.Count > 0 ? SuppressOutcome.Suppressed : SuppressOutcome.NothingToDo;
        }, cancellationToken);

    public Task<int> CountManualAsync(CancellationToken cancellationToken = default) =>
        _dbContext.Subscribers
            .Where(s => s.SuppressedAtUtc != null && s.SuppressionReason == SuppressionReasons.Manual)
            .Select(s => s.EmailNormalised)
            .Distinct()
            .CountAsync(cancellationToken);

    // Shape returned by the locking snapshot query. A record rather than the DTO because EF
    // materialises SqlQuery results by column name onto a type with settable members.
    private sealed class SuppressedRow
    {
        public Guid Id { get; set; }
        public string? Origin { get; set; }
        public string? SuppressionReason { get; set; }
        public DateTime? SuppressedAtUtc { get; set; }
    }
}
