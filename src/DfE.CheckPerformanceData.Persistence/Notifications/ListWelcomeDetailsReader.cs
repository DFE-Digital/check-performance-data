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
        var list = await dbContext.MailingLists
            .Where(l => l.Id == mailingListId).Select(l => new { l.Name, l.NameCollection })
            .SingleOrDefaultAsync(cancellationToken);
        if (list is null) return null;

        // A membership of any confirmed row on the same address keeps the welcome, as the claim's
        // membership check counts the address and not the row. The names come only from this
        // subscriber row's own membership: another account on the mailbox may use another name.
        var email = await dbContext.Subscribers
            .Where(s => s.Id == subscriberId).Select(s => s.EmailNormalised).SingleOrDefaultAsync(cancellationToken);
        if (email is null) return null;

        var membership = await dbContext.ListSubscriptions
            .Where(s => s.MailingListId == mailingListId)
            .Where(StillSubscribed.ListMemberOn(email))
            .OrderByDescending(s => s.SubscriberId == subscriberId)
            .Select(s => new { Own = s.SubscriberId == subscriberId, s.FirstName, s.LastName })
            .FirstOrDefaultAsync(cancellationToken);
        if (membership is null) return null;
        // A list that collects no names shows none, even names given while it still asked. A welcome
        // held in the outbox is composed when it goes, so it follows the setting at that time.
        return membership.Own && list.NameCollection != NameCollection.None
            ? new ListWelcomeDetails(list.Name, membership.FirstName, membership.LastName)
            : new ListWelcomeDetails(list.Name, null, null);
    }
}
