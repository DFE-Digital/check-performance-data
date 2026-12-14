using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

public sealed class ListWelcomeDetailsReader(IPortalDbContext dbContext) : IListWelcomeDetailsReader
{
    public async Task<ListWelcomeDetails?> GetAsync(
        Guid mailingListId, Guid subscriberId, CancellationToken cancellationToken = default)
    {
        // The list is read through the soft-delete filter: a deleted list has no welcome to send.
        var name = await dbContext.MailingLists
            .Where(l => l.Id == mailingListId).Select(l => l.Name).SingleOrDefaultAsync(cancellationToken);
        if (name is null) return null;

        // The membership of this subscriber row first, then any confirmed row on the same address,
        // as the claim's membership check counts the address and not the row.
        var email = await dbContext.Subscribers
            .Where(s => s.Id == subscriberId).Select(s => s.EmailNormalised).SingleOrDefaultAsync(cancellationToken);
        if (email is null) return null;

        var membership = await dbContext.ListSubscriptions
            .Where(s => s.MailingListId == mailingListId && s.Subscriber.EmailNormalised == email
                     && s.Subscriber.ConfirmedAtUtc != null)
            .OrderByDescending(s => s.SubscriberId == subscriberId)
            .Select(s => new { s.FirstName, s.LastName })
            .FirstOrDefaultAsync(cancellationToken);
        return membership is null ? null : new ListWelcomeDetails(name, membership.FirstName, membership.LastName);
    }
}
