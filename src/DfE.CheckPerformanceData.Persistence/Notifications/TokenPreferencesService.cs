using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The preferences page behind the link in the emails of a subscriber with no DfE Sign-in account.
//
// The token names the subscriber, and nothing else does: a page or list id from the request only
// says which of that subscriber's own subscriptions to stop. The page lists that row's
// subscriptions, but a stop acts on every subscriber row with the same address, like the one-click
// unsubscribe link. The person reading the email means "stop emailing me about this", and a DfE
// Sign-in account on the same mailbox would otherwise keep sending the same email.
public sealed class TokenPreferencesService(IPortalDbContext dbContext, TimeProvider? clock = null)
    : ITokenPreferencesService
{
    public async Task<TokenPreferences?> GetAsync(string token, CancellationToken cancellationToken = default)
    {
        if (await SubscriberForAsync(token, cancellationToken) is not { } subscriberId) return null;

        // The query filters hide a deleted page and a deleted list, so neither is offered.
        var pageIds = dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == subscriberId)
            .Select(s => s.PageNodeId);
        var pages = await dbContext.PageNodes
            .Where(p => pageIds.Contains(p.Id))
            .OrderBy(p => p.Title).ThenBy(p => p.Id)
            .Select(p => new TokenPreferencesPage(p.Id, p.Title, p.Path))
            .ToListAsync(cancellationToken);

        var lists = await dbContext.ListSubscriptions
            .Where(s => s.SubscriberId == subscriberId)
            .OrderBy(s => s.MailingList.Name).ThenBy(s => s.MailingListId)
            .Select(s => new TokenPreferencesList(s.MailingListId, s.MailingList.Name))
            .ToListAsync(cancellationToken);

        // The subscriber can be erased after the token was found. The page then fails safe, like a
        // dead link, and does not show an error.
        var cadence = await dbContext.Subscribers
            .Where(s => s.Id == subscriberId)
            .Select(s => s.DigestCadence)
            .SingleOrDefaultAsync(cancellationToken);
        if (cadence is null) return null;

        return new TokenPreferences(pages, lists, cadence);
    }

    public async Task<bool> StopPageAsync(string token, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (await AddressForAsync(token, cancellationToken) is not { } address) return false;

        await SubscriptionRemoval.RemoveAsync(
            dbContext, s => s.EmailNormalised == address, pageNodeId, null, cancellationToken, clock: clock);
        return true;
    }

    public async Task<bool> LeaveListAsync(string token, Guid mailingListId, CancellationToken cancellationToken = default)
    {
        if (await AddressForAsync(token, cancellationToken) is not { } address) return false;

        await SubscriptionRemoval.RemoveAsync(
            dbContext, s => s.EmailNormalised == address, null, mailingListId, cancellationToken, clock: clock);
        return true;
    }

    public async Task<bool> SetCadenceAsync(string token, string cadence, CancellationToken cancellationToken = default)
    {
        if (!DigestCadence.IsKnown(cadence)) return false;
        if (await SubscriberForAsync(token, cancellationToken) is not { } subscriberId) return false;

        // Only the row the link names. A person who also has a sign-in account chooses there.
        return await dbContext.Subscribers
            .Where(s => s.Id == subscriberId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.DigestCadence, cadence), cancellationToken) > 0;
    }

    private async Task<string?> AddressForAsync(string token, CancellationToken cancellationToken)
    {
        if (await SubscriberForAsync(token, cancellationToken) is not { } subscriberId) return null;

        return await dbContext.Subscribers
            .Where(s => s.Id == subscriberId)
            .Select(s => s.EmailNormalised)
            .SingleOrDefaultAsync(cancellationToken);
    }

    // Unknown, revoked, expired, other-purpose and signed-in-row tokens all give null, so a guess cannot be told
    // from a link that stopped working.
    private async Task<Guid?> SubscriberForAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        if (hash is null) return null;

        var scope = SubscriberTokenScope.ManagePreferences.ToString();
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        // Only a row with no DfE Sign-in account. Sign-in revokes these links when it claims or
        // merges the row; this check holds even if a row gets an account some other way.
        return await dbContext.SubscriberTokens
            .Where(t => t.TokenHash == hash && t.Scope == scope && t.RevokedAtUtc == null
                        && (t.ExpiresAtUtc == null || t.ExpiresAtUtc > now)
                        && t.Subscriber.UserSub == null)
            .Select(t => (Guid?)t.SubscriberId)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
