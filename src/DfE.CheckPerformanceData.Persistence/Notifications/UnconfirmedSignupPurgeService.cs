using System.Linq.Expressions;
using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// Deletes sign-ups that nobody confirmed. A request from someone who is not signed in lives in
/// two places only: an anonymous subscriber row with no confirmation time, and the confirmation
/// token that carries any name they typed. The list or page membership is created at the moment
/// they confirm, so there is no pending membership row to remove.
///
/// Everything runs in one transaction. The subscription ledger needs no entry: only rows with no
/// memberships are deleted, so the ledger triggers never fire. The email log holds the
/// confirmation emails sent to the address, so those rows go too. Only those rows: another account
/// can share the mailbox, and its emails stay in the log.
/// </summary>
public sealed class UnconfirmedSignupPurgeService(
    IPortalDbContext dbContext, TimeProvider? clock = null) : IUnconfirmedSignupPurgeService
{
    private const string ConfirmScope = nameof(SubscriberTokenScope.ConfirmAddress);

    private static readonly string[] ConfirmationTemplateKeys =
        [EmailLogTemplateKeys.ListSignupConfirmation, EmailLogTemplateKeys.PageFollowConfirmation];

    private static readonly string[] ConfirmationReferences =
        [EmailLogTemplateKeys.ListSignupConfirmationReference, EmailLogTemplateKeys.PageFollowConfirmationReference];

    private static Expression<Func<Subscriber, bool>> Doomed(DateTime cutoffUtc) =>
        s => s.UserSub == null
            && s.ConfirmedAtUtc == null
            && s.SuppressedAtUtc == null
            && s.CreatedAtUtc < cutoffUtc
            && !s.ListSubscriptions.Any()
            && !s.PageSubscriptions.Any()
            && !s.Tokens.Any(t => t.CreatedAtUtc >= cutoffUtc);

    public Task<UnconfirmedSignupPurgeResult> PurgeAsync(
        DateTime cutoffUtc, CancellationToken cancellationToken = default) =>
        dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();

            // The newest request for an address, not the row's creation time, sets the clock: asking
            // again for a confirmation email starts the wait again.
            var doomed = await dbContext.Subscribers
                .Where(Doomed(cutoffUtc))
                .Select(s => new { s.Id, s.EmailNormalised })
                .ToListAsync(cancellationToken);

            var ids = doomed.Select(d => d.Id).ToArray();

            // Tokens go with the subscriber (cascade). The delete repeats the whole test: a person
            // who confirms, or asks again, after the select above must not lose their row.
            var subscribers = ids.Length == 0
                ? 0
                : await dbContext.Subscribers
                    .Where(s => ids.Contains(s.Id))
                    .Where(Doomed(cutoffUtc))
                    .ExecuteDeleteAsync(cancellationToken);

            // Rows that survived keep their confirmation emails.
            var survivorEmails = subscribers == ids.Length
                ? []
                : await dbContext.Subscribers
                    .Where(s => ids.Contains(s.Id))
                    .Select(s => s.EmailNormalised)
                    .ToListAsync(cancellationToken);
            var emails = doomed.Select(d => d.EmailNormalised).Distinct()
                .Where(e => !survivorEmails.Contains(e)).ToArray();

            var emailLogRows = emails.Length == 0
                ? 0
                : await dbContext.EmailLogEntries
                    .Where(e => emails.Contains(e.Recipient)
                        && (ConfirmationTemplateKeys.Contains(e.TemplateKey)
                            || ConfirmationReferences.Contains(e.ClientReference!)))
                    .ExecuteDeleteAsync(cancellationToken);

            // A confirmed or signed-in person may have asked for another list and never
            // clicked. That request is just an unused token, and any name typed with it.
            var pendingRequests = await dbContext.SubscriberTokens
                .Where(t => t.Scope == ConfirmScope
                    && t.UsedAtUtc == null
                    && t.CreatedAtUtc < cutoffUtc)
                .ExecuteDeleteAsync(cancellationToken);

            var result = new UnconfirmedSignupPurgeResult(subscribers, pendingRequests, emailLogRows);

            if (result.Total > 0)
            {
                // Counts only. The automatic audit cannot see an ExecuteDelete.
                dbContext.AuditEntries.Add(new AuditEntry
                {
                    EntityType = "Subscriber",
                    EntityId = "unconfirmed-signups",
                    Action = "PurgeUnconfirmed",
                    NewValues = JsonSerializer.Serialize(new
                    {
                        subscriberRows = subscribers,
                        pendingRequests,
                        emailLogRows,
                        cutoffUtc
                    }),
                    Timestamp = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                    UserId = "system"
                });
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return result;
        }, cancellationToken);
}
