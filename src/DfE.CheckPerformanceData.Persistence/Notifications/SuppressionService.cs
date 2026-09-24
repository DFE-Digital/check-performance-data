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
        Guid subscriberId, string? userId, CancellationToken cancellationToken = default)
    {
        var email = await _dbContext.Subscribers
            .Where(s => s.Id == subscriberId && s.SuppressedAtUtc != null)
            .Select(s => s.EmailNormalised)
            .SingleOrDefaultAsync(cancellationToken);

        if (email is null) return false;

        // Snapshotted before clearing, so the audit records what was true rather than what the
        // update is about to make true.
        var rows = await _dbContext.Subscribers
            .Where(s => s.EmailNormalised == email && s.SuppressedAtUtc != null)
            .Select(s => new { s.Id, s.SuppressionReason, s.SuppressedAtUtc })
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
    }
}
