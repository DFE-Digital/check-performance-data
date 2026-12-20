using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Mints and redeems the unsubscribe capabilities that travel in emails.
//
// The design is lifted deliberately from ShareTokenService, because the threat is the same: an
// opaque string in a URL that grants an action without a login.
//
//  - 32 bytes (256 bits) from RandomNumberGenerator, base64url encoded. Not a Guid, not a sequence.
//  - Only the SHA-256 hash is stored, so a database read cannot reveal a live token.
//  - Redemption compares with CryptographicOperations.FixedTimeEquals, so a timing side channel
//    cannot leak how many leading bytes of a guess were right.
//
// One deliberate difference from share tokens: an unsubscribe token is not single-use. A mail client
// acting on List-Unsubscribe may fire the request more than once, and the second attempt has to
// report success. It acts only once: a later firing removes nothing. The page a person sees for a used link says it "has already been used or is no longer
// valid", so it does not read as a failure after they used it. Telling somebody their link is invalid
// immediately after they used it is the failure mode GOV.UK Notify's terms exist to prevent.
public sealed class SubscriberTokenService(
    IPortalDbContext dbContext, ISettingService settings, TimeProvider? clock = null)
    : ISubscriberTokenService
{
    private const int TokenByteLength = 32;

    // The months an emailed link keeps working when nothing sets it.
    internal const int DefaultLifetimeMonths = 12;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<string> MintAsync(
        Guid subscriberId,
        SubscriberTokenScope scope,
        Guid? pageNodeId = null,
        Guid? mailingListId = null,
        string? emailNormalised = null,
        PendingConfirmDetails? confirm = null,
        CancellationToken cancellationToken = default)
    {
        var token = Base64UrlEncode(RandomNumberGenerator.GetBytes(TokenByteLength));

        // FindAsync also sees a subscriber row added in this context and not saved yet.
        var subscriber = await dbContext.Subscribers.FindAsync([subscriberId], cancellationToken)
            ?? throw new InvalidOperationException("A token can only be minted for an existing subscriber.");

        // Minting ends no other link. The email that carries a new preferences link may not go out,
        // so the earlier links end only when GOV.UK Notify accepts it. See
        // RevokeEarlierPreferencesLinksAsync.
        dbContext.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(),
            SubscriberId = subscriberId,
            // The address the email goes to when the caller knows it. A reclaimed send keeps its
            // claim-time address, so the subscriber's own may have moved on since.
            EmailNormalised = emailNormalised ?? subscriber.EmailNormalised,
            TokenHash = Hash(token),
            Scope = scope.ToString(),
            PageNodeId = pageNodeId,
            MailingListId = mailingListId,
            CreatedAtUtc = Now,
            // A link in a sent email keeps working for the configured number of months. A confirm
            // link has its own short life, which whoever sends it sets, and carries its parked
            // names and source page from the first insert.
            ExpiresAtUtc = scope == SubscriberTokenScope.ConfirmAddress
                ? confirm?.ExpiresAtUtc
                : Now.AddMonths(await LifetimeMonthsAsync()),
            PendingFirstName = confirm?.Names.First,
            PendingLastName = confirm?.Names.Last,
            PendingSourcePageNodeId = confirm?.SourcePageNodeId
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        // The plaintext is returned once here and never persisted.
        return token;
    }

    private async Task<int> LifetimeMonthsAsync()
    {
        // A cleared or nonsense value must not give a link that never expires or is dead on arrival.
        var months = await settings.GetIntAsync(SettingKeys.NotificationsLinkLifetimeMonths);
        // A value saved before the ceiling existed must not make AddMonths throw on every send.
        return months > 0 ? Math.Min(months, NotificationRetention.LinkLifetimeMostMonths) : DefaultLifetimeMonths;
    }

    public async Task RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        var hash = Hash(token);
        var now = Now;

        await dbContext.SubscriberTokens
            .Where(t => t.TokenHash == hash && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), cancellationToken);
    }

    public Task RevokePreferencesLinksBeforeAsync(
        IReadOnlyCollection<string> sentTokens, CancellationToken cancellationToken = default) =>
        RevokeEarlierPreferencesLinksCoreAsync(sentTokens, null, cancellationToken);

    public Task RevokeEarlierPreferencesLinksAsync(
        IReadOnlyCollection<string> sentTokens, Guid sendId, CancellationToken cancellationToken = default) =>
        RevokeEarlierPreferencesLinksCoreAsync(sentTokens, sendId, cancellationToken);

    private async Task RevokeEarlierPreferencesLinksCoreAsync(
        IReadOnlyCollection<string> sentTokens, Guid? sendId, CancellationToken cancellationToken)
    {
        if (sentTokens.Count == 0) return;

        var scopeName = nameof(SubscriberTokenScope.ManagePreferences);
        var hashes = sentTokens.Select(Hash).ToList();
        var sent = await dbContext.SubscriberTokens
            .Where(t => hashes.Contains(t.TokenHash) && t.Scope == scopeName)
            .Select(t => new { t.Id, t.SubscriberId, t.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        if (sent.Count == 0) return;

        // The limit is the time the send was queued. A link made after that, such as the one on
        // a confirmed sign-up page, is newer than this email and stays live.
        var queuedAtUtc = sendId is { } id
            ? await dbContext.NotificationSends
                .Where(s => s.Id == id)
                .Select(s => (DateTime?)s.CreatedAtUtc)
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        var now = Now;
        var sentIds = sent.Select(t => t.Id).ToList();
        foreach (var group in sent.GroupBy(t => t.SubscriberId))
        {
            var subscriberId = group.Key;
            var before = queuedAtUtc ?? group.Min(t => t.CreatedAtUtc);
            await dbContext.SubscriberTokens
                .Where(t => t.SubscriberId == subscriberId && t.Scope == scopeName && t.RevokedAtUtc == null
                            && t.CreatedAtUtc < before && !sentIds.Contains(t.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, now), cancellationToken);
        }
    }

    public async Task<UnsubscribeTarget?> DescribeAsync(
        string token, CancellationToken cancellationToken = default)
    {
        var row = await FindUnsubscribeAsync(token, cancellationToken);
        if (row is null) return null;

        var scope = ParseScope(row.Scope);
        return new UnsubscribeTarget
        {
            Scope = scope,
            Description = await DescribeTargetAsync(scope, row, cancellationToken),
            AlreadyUnsubscribed = row.UsedAtUtc is not null
        };
    }

    public async Task<bool> RedeemAsync(string token, CancellationToken cancellationToken = default)
    {
        var row = await FindUnsubscribeAsync(token, cancellationToken);
        if (row is null) return false;

        // A used link reports success again but acts on nothing again. The first use did all the
        // work, and the stamp is committed with it, so a repeat firing has nothing left to do.
        // Acting again would end a follow or a membership the person has made since, for the whole
        // life of the link, on a request that needs no sign-in.
        if (row.UsedAtUtc is not null) return true;

        // The work and the stamp are one transaction, and the link is locked first. Two requests
        // for one link take turns, and the second reads the stamp again once it has the lock. A
        // failure between the work and the stamp undoes the work, so the link is never effective
        // yet unmarked.
        return await dbContext.ExecuteInTransactionAsync(
            () => RedeemLockedAsync(row, cancellationToken), cancellationToken);
    }

    private async Task<bool> RedeemLockedAsync(SubscriberToken row, CancellationToken cancellationToken)
    {
        var state = await dbContext.Database.SqlQuery<LockedTokenState>($"""
            SELECT used_at_utc AS "UsedAtUtc", revoked_at_utc AS "RevokedAtUtc" FROM subscriber_tokens
            WHERE id = {row.Id}
            FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);

        // Purged or revoked while this request waited: the link is no longer valid.
        if (state is null || state.RevokedAtUtc is not null) return false;

        // Used while this request waited. The first use did the work, and whatever the person has
        // joined since is theirs.
        if (state.UsedAtUtc is not null) return true;

        // Every scope acts on every row on the address the link was sent to, not just the row the
        // token was minted for. Two DfE Sign-in accounts on one mailbox can both follow a page or
        // join a list, and the person who clicked the link in their inbox means "stop emailing me
        // about this", not "stop emailing whichever account this token happened to name".
        // Widening only ever reduces mail to that mailbox, so it is the safe direction for a link
        // that needs no sign-in to use. The address is the token's own, recorded at mint: after an
        // address move, an old mailbox's link must not stop mail at the new address.
        var address = row.EmailNormalised;

        // A targeted scope with no target is malformed rather than the request being wrong. It
        // removes nothing and revokes nothing (no target would mean "everything"), is marked used
        // so it stops being retried, and reports success so the person is not told their link is
        // broken. Every other scope also revokes the confirm links sent earlier for the same
        // target, through SubscriptionRemoval: an unsubscribe outranks them. A deleted list's
        // memberships are included, so an old unsubscribe link still works after the list is gone.
        var target = ParseScope(row.Scope) switch
        {
            SubscriberTokenScope.UnsubscribePage when row.PageNodeId is { } pageId => (Valid: true, Page: (Guid?)pageId, List: (Guid?)null),
            SubscriberTokenScope.UnsubscribeList when row.MailingListId is { } listId => (Valid: true, Page: null, List: listId),
            SubscriberTokenScope.UnsubscribeAll => (Valid: true, Page: null, List: null),
            SubscriberTokenScope.UnsubscribeAllPages => (Valid: true, Page: null, List: null),
            _ => (Valid: false, Page: null, List: null)
        };
        if (target.Valid)
        {
            await SubscriptionRemoval.RemoveAsync(
                dbContext, s => s.EmailNormalised == address, target.Page, target.List, cancellationToken,
                pagesOnly: row.Scope == nameof(SubscriberTokenScope.UnsubscribeAllPages),
                clock: _clock);
        }

        // Stamped, not deleted. The row is what lets a second firing of the same List-Unsubscribe
        // request answer "already done" instead of "no longer valid".
        row.UsedAtUtc ??= Now;
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private sealed record LockedTokenState(DateTime? UsedAtUtc, DateTime? RevokedAtUtc);

    // ── Internals ───────────────────────────────────────────────────────────

    // Only the four unsubscribe scopes, spelled exactly as stored, are unsubscribe links. A
    // confirmation link, a preferences link, or a scope this build does not know stops nothing
    // and is not marked used.
    private static readonly HashSet<string> UnsubscribeScopes = new(StringComparer.Ordinal)
    {
        nameof(SubscriberTokenScope.UnsubscribePage),
        nameof(SubscriberTokenScope.UnsubscribeList),
        nameof(SubscriberTokenScope.UnsubscribeAll),
        nameof(SubscriberTokenScope.UnsubscribeAllPages)
    };

    private async Task<SubscriberToken?> FindUnsubscribeAsync(string token, CancellationToken cancellationToken)
    {
        var row = await FindAsync(token, cancellationToken);
        return row is not null && UnsubscribeScopes.Contains(row.Scope) ? row : null;
    }

    private async Task<SubscriberToken?> FindAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        var hash = Hash(token);

        // The hash column is unique, so this is a single index seek. The constant-time comparison
        // below is belt and braces over that: the lookup already cannot be probed byte by byte, but
        // the comparison costs nothing and keeps the pattern identical to the share-token path.
        var candidate = await dbContext.SubscriberTokens
            .SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        if (candidate is null || candidate.RevokedAtUtc is not null) return null;

        if (candidate.ExpiresAtUtc is { } expiry && expiry <= Now) return null;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate.TokenHash), Encoding.UTF8.GetBytes(hash))
            ? candidate
            : null;
    }

    private async Task<string> DescribeTargetAsync(
        SubscriberTokenScope scope, SubscriberToken row, CancellationToken cancellationToken)
    {
        switch (scope)
        {
            case SubscriberTokenScope.UnsubscribePage when row.PageNodeId is { } pageId:
            {
                // IgnoreQueryFilters: an editor may have deleted the page since the email went out,
                // and "a page that no longer exists" is still a truthful thing to name.
                var title = await dbContext.PageNodes
                    .IgnoreQueryFilters()
                    .Where(p => p.Id == pageId)
                    .Select(p => p.Title)
                    .SingleOrDefaultAsync(cancellationToken);
                return string.IsNullOrWhiteSpace(title) ? "a page you were following" : title;
            }

            case SubscriberTokenScope.UnsubscribeList when row.MailingListId is { } listId:
            {
                var name = await dbContext.MailingLists
                    .Where(l => l.Id == listId)
                    .Select(l => l.Name)
                    .SingleOrDefaultAsync(cancellationToken);
                return string.IsNullOrWhiteSpace(name) ? "a mailing list you joined" : name;
            }

            case SubscriberTokenScope.UnsubscribeAllPages:
                return "every page you follow";

            case SubscriberTokenScope.UnsubscribeAll:
                return "every page you follow and every mailing list you joined";

            default:
                return "a page or mailing list you follow";
        }
    }

    // Called only on a row that FindUnsubscribeAsync let through, so the name is always one of
    // the unsubscribe scopes.
    private static SubscriberTokenScope ParseScope(string stored) =>
        Enum.Parse<SubscriberTokenScope>(stored);

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// The stored form of a token, for callers that need to look one up themselves. Exposed rather
    /// than reimplemented so there is exactly one definition of how a token becomes a row.
    /// </summary>
    public static string? HashForLookup(string? token) =>
        string.IsNullOrWhiteSpace(token) ? null : Hash(token);

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
