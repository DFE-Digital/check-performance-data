using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The preferences page behind the link in the emails of a subscriber with no DfE Sign-in account.
//
// The token names the subscriber, and nothing else does: a page or list id from the request only
// says which of that subscriber's own subscriptions to stop. A stop acts on the token's subscriber
// row only, unlike a one-click unsubscribe link, because this page lists that row's subscriptions.
public sealed class TokenPreferencesService(IPortalDbContext dbContext) : ITokenPreferencesService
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

        return new TokenPreferences(pages, lists);
    }

    public async Task<bool> StopPageAsync(string token, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (await SubscriberForAsync(token, cancellationToken) is not { } subscriberId) return false;

        await dbContext.PageSubscriptions
            .Where(s => s.SubscriberId == subscriberId && s.PageNodeId == pageNodeId)
            .ExecuteDeleteAsync(cancellationToken);
        return true;
    }

    public async Task<bool> LeaveListAsync(string token, Guid mailingListId, CancellationToken cancellationToken = default)
    {
        if (await SubscriberForAsync(token, cancellationToken) is not { } subscriberId) return false;

        await dbContext.ListSubscriptions
            .Where(s => s.SubscriberId == subscriberId && s.MailingListId == mailingListId)
            .ExecuteDeleteAsync(cancellationToken);
        return true;
    }

    // Unknown, revoked, expired, other-purpose and signed-in-row tokens all give null, so a guess cannot be told
    // from a link that stopped working.
    private async Task<Guid?> SubscriberForAsync(string token, CancellationToken cancellationToken)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        if (hash is null) return null;

        var scope = SubscriberTokenScope.ManagePreferences.ToString();
        var now = DateTime.UtcNow;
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
