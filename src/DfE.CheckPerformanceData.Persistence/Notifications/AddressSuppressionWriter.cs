using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The one "suppress every row on this address" write, shared by the automatic delivery-status
// reconciler and the admin's manual turn-off, so the lock order and the shape of the audit trail
// can never drift apart between the two paths. Does not open its own transaction — the caller's
// does, because one caller (the reconciler) is already inside one and the other (the admin
// service) manages its own retry-on-fault wrapper around this call.
internal static class AddressSuppressionWriter
{
    /// <summary>
    /// Locks every subscriber row on <paramref name="email"/>, in id order — the same order the
    /// suppressions admin lift and the identity merge take theirs — then suppresses whichever of
    /// them are not already suppressed and writes one audit entry per row, carrying
    /// <paramref name="auditPayload"/> and no address. Returns the ids actually suppressed; empty
    /// if the address has no rows or every row was already suppressed.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> SuppressAsync(
        IPortalDbContext dbContext, string email, string reason, string auditPayload, string? userId,
        DateTime now, CancellationToken cancellationToken)
    {
        var lockedIds = await dbContext.Database
            .SqlQuery<Guid>($"""
                SELECT id FROM subscribers
                WHERE email_normalised = {email}
                ORDER BY id
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken);

        if (lockedIds.Count == 0) return [];

        var suppressedIds = await dbContext.Database
            .SqlQuery<Guid>($"""
                UPDATE subscribers SET suppressed_at_utc = {now}, suppression_reason = {reason}
                WHERE id = ANY({lockedIds.ToArray()}) AND suppressed_at_utc IS NULL
                RETURNING id
                """)
            .ToListAsync(cancellationToken);

        if (suppressedIds.Count == 0) return [];

        foreach (var subscriberId in suppressedIds)
        {
            dbContext.AuditEntries.Add(new AuditEntry
            {
                EntityType = "Subscriber",
                EntityId = subscriberId.ToString(),
                Action = "Suppress",
                NewValues = auditPayload,
                Timestamp = now,
                UserId = userId
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return suppressedIds;
    }

    /// <summary>The payload shape both callers write — the reason plus whatever else identifies
    /// what triggered the suppression, never the address.</summary>
    public static string Payload(object fields) => JsonSerializer.Serialize(fields);
}
