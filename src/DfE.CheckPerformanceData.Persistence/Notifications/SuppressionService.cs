using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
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

    public SuppressionService(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        _dbContext.Subscribers.CountAsync(s => s.SuppressedAtUtc != null, cancellationToken);

    public async Task<IReadOnlyList<SuppressedSubscriber>> ListAsync(
        int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var skip = Math.Max(0, (page - 1) * pageSize);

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

    public async Task<bool> UnsuppressAsync(
        Guid subscriberId, string? userId, CancellationToken cancellationToken = default) =>
        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared first: EnableRetryOnFailure re-runs this whole delegate on a transient fault.
            // Without clearing, a prior attempt's AuditEntry objects would still be tracked as
            // Added, and the retry's own Add calls would save a second set alongside them.
            _dbContext.ChangeTracker.Clear();

            var email = await _dbContext.Subscribers
                .Where(s => s.Id == subscriberId && s.SuppressedAtUtc != null)
                .Select(s => s.EmailNormalised)
                .SingleOrDefaultAsync(cancellationToken);

            if (email is null) return false;

            // Locked and snapshotted in one statement, inside the transaction: a second admin
            // lifting the same address, or the reconciler suppressing another row for it, is
            // resolved by Postgres's own row locking rather than a race between separate
            // autocommitted reads, updates and audit writes. Whichever call gets here first holds
            // every row for the address until it commits; the other blocks here, and once
            // unblocked sees the rows this call already cleared and finds nothing left to lift.
            var rows = await _dbContext.Database
                .SqlQuery<SuppressedRow>($"""
                    SELECT id AS "Id", suppression_reason AS "SuppressionReason",
                           suppressed_at_utc AS "SuppressedAtUtc"
                    FROM subscribers
                    WHERE email_normalised = {email} AND suppressed_at_utc IS NOT NULL
                    FOR UPDATE
                    """)
                .ToListAsync(cancellationToken);

            if (rows.Count == 0) return false;

            var now = DateTime.UtcNow;

            await _dbContext.Subscribers
                .Where(s => s.EmailNormalised == email && s.SuppressedAtUtc != null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.SuppressedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.SuppressionReason, (string?)null)
                    .SetProperty(s => s.SuppressionClearedAtUtc, now), cancellationToken);

            foreach (var row in rows)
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
            return true;
        }, cancellationToken);

    // Shape returned by the locking snapshot query. A record rather than the DTO because EF
    // materialises SqlQuery results by column name onto a type with settable members.
    private sealed class SuppressedRow
    {
        public Guid Id { get; set; }
        public string? SuppressionReason { get; set; }
        public DateTime? SuppressedAtUtc { get; set; }
    }
}
