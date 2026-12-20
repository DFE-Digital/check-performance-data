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
/// The subscribers go in batches of ordered ids, one transaction each, as the other purges do, so
/// a large backlog never holds one long transaction. A confirmation link that has not expired
/// keeps its sign-up, whatever the wait setting says. The subscription ledger needs no entry:
/// only rows with no memberships are deleted, so the ledger triggers never fire. The email log
/// holds the confirmation emails sent to the address, so those rows go too. Only those rows:
/// another account can share the mailbox, and its emails stay in the log.
/// </summary>
public sealed class UnconfirmedSignupPurgeService(
    IPortalDbContext dbContext, TimeProvider? clock = null, int batchSize = 500) : IUnconfirmedSignupPurgeService
{
    private const string ConfirmScope = nameof(SubscriberTokenScope.ConfirmAddress);

    private static readonly string[] ConfirmationTemplateKeys =
        [EmailLogTemplateKeys.ListSignupConfirmation, EmailLogTemplateKeys.PageFollowConfirmation];

    private static readonly string[] ConfirmationReferences =
        [EmailLogTemplateKeys.ListSignupConfirmationReference, EmailLogTemplateKeys.PageFollowConfirmationReference];

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly int _batchSize = batchSize >= 1
        ? batchSize
        : throw new ArgumentOutOfRangeException(nameof(batchSize));

    // A token still inside its stored lifetime is a link somebody can click, so it keeps its row.
    private static Expression<Func<Subscriber, bool>> Doomed(DateTime cutoffUtc, DateTime nowUtc) =>
        s => s.UserSub == null
            && s.ConfirmedAtUtc == null
            && s.SuppressedAtUtc == null
            && s.CreatedAtUtc < cutoffUtc
            && !s.ListSubscriptions.Any()
            && !s.PageSubscriptions.Any()
            && !s.Tokens.Any(t => t.CreatedAtUtc >= cutoffUtc || t.ExpiresAtUtc > nowUtc);

    public async Task<UnconfirmedSignupPurgeResult> PurgeAsync(
        DateTime cutoffUtc, CancellationToken cancellationToken = default)
    {
        int subscribers = 0, emailLogRows = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (seen, batch) = await PurgeBatchAsync(cutoffUtc, cancellationToken);
            subscribers += batch.Subscribers;
            emailLogRows += batch.EmailLogRows;
            if (seen < _batchSize || batch.Subscribers == 0) break;
        }

        var pendingRequests = await PurgePendingRequestsAsync(cutoffUtc, cancellationToken);
        return new UnconfirmedSignupPurgeResult(subscribers, pendingRequests, emailLogRows);
    }

    private Task<(int Seen, UnconfirmedSignupPurgeResult Result)> PurgeBatchAsync(
        DateTime cutoffUtc, CancellationToken cancellationToken) =>
        dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            var nowUtc = _clock.GetUtcNow().UtcDateTime;

            // The newest request for an address, not the row's creation time, sets the clock: asking
            // again for a confirmation email starts the wait again.
            var doomed = await dbContext.Subscribers
                .Where(Doomed(cutoffUtc, nowUtc))
                .OrderBy(s => s.Id)
                .Select(s => new { s.Id, s.EmailNormalised })
                .Take(_batchSize)
                .ToListAsync(cancellationToken);

            var ids = doomed.Select(d => d.Id).ToArray();

            // Tokens go with the subscriber (cascade). The delete repeats the whole test: a person
            // who confirms, or asks again, after the select above must not lose their row.
            var subscribers = ids.Length == 0
                ? 0
                : await dbContext.Subscribers
                    .Where(s => ids.Contains(s.Id))
                    .Where(Doomed(cutoffUtc, nowUtc))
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

            var result = new UnconfirmedSignupPurgeResult(subscribers, 0, emailLogRows);
            await AuditAsync(result, cutoffUtc, cancellationToken);
            return (doomed.Count, result);
        }, cancellationToken);

    // A confirmed or signed-in person may have asked for another list and never clicked. That
    // request is just an unused token, and any name typed with it. A link still inside its
    // lifetime is left to expire first.
    private Task<int> PurgePendingRequestsAsync(DateTime cutoffUtc, CancellationToken cancellationToken) =>
        dbContext.ExecuteInTransactionAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            var nowUtc = _clock.GetUtcNow().UtcDateTime;
            var pendingRequests = await dbContext.SubscriberTokens
                .Where(t => t.Scope == ConfirmScope
                    && t.UsedAtUtc == null
                    && t.CreatedAtUtc < cutoffUtc
                    && (t.ExpiresAtUtc == null || t.ExpiresAtUtc <= nowUtc))
                .ExecuteDeleteAsync(cancellationToken);
            await AuditAsync(new UnconfirmedSignupPurgeResult(0, pendingRequests, 0), cutoffUtc, cancellationToken);
            return pendingRequests;
        }, cancellationToken);

    // Counts only. The automatic audit cannot see an ExecuteDelete.
    private async Task AuditAsync(
        UnconfirmedSignupPurgeResult result, DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        if (result.Total == 0) return;
        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "Subscriber",
            EntityId = "unconfirmed-signups",
            Action = "PurgeUnconfirmed",
            NewValues = JsonSerializer.Serialize(new
            {
                subscriberRows = result.Subscribers,
                pendingRequests = result.PendingRequests,
                emailLogRows = result.EmailLogRows,
                cutoffUtc
            }),
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = "system"
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
