using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Reads subscription state for a page render. Lives in Persistence and talks to the shared
// DbContext directly, mirroring ShareTokenService and the read-side metrics queries; the interface
// sits in Application so the views and controllers depend only on the abstraction.
//
// Every query here runs on a public content page, so each is a single indexed lookup with no
// projection of anything personal — the answer is a bool or a count, never an address.
public sealed class SubscriptionReader : ISubscriptionReader
{
    private readonly IPortalDbContext _dbContext;

    public SubscriptionReader(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<bool> IsFollowingPageAsync(
        string userSub, Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || pageNodeId == Guid.Empty)
            return Task.FromResult(false);

        // Joined rather than two round trips: the widget renders inside the page and a second
        // query per widget would make a page with several of them measurably slower.
        return _dbContext.PageSubscriptions
            .AnyAsync(
                s => s.PageNodeId == pageNodeId && s.Subscriber.UserSub == userSub,
                cancellationToken);
    }

    public Task<bool> IsOnListAsync(
        string userSub, Guid mailingListId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userSub) || mailingListId == Guid.Empty)
            return Task.FromResult(false);

        return _dbContext.ListSubscriptions
            .AnyAsync(
                s => s.MailingListId == mailingListId && s.Subscriber.UserSub == userSub,
                cancellationToken);
    }

    public async Task<MailingListDto?> GetListByKeyAsync(
        string listKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(listKey))
            return null;

        // Keys are stored lower-cased; an editor typing "KS4-Updates" into a widget prop must find
        // the same list as one typing "ks4-updates".
        var normalised = listKey.Trim().ToLowerInvariant();

        return await _dbContext.MailingLists
            .Where(l => l.Key == normalised)
            .Select(l => new MailingListDto
            {
                Id = l.Id,
                Key = l.Key,
                Name = l.Name,
                Description = l.Description,
                IsActive = l.IsActive,
                NameCollection = l.NameCollection
            })
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<int> CountPageFollowersAsync(Guid pageNodeId, CancellationToken cancellationToken = default)
    {
        if (pageNodeId == Guid.Empty)
            return Task.FromResult(0);

        // Deliberately counts suppressed subscribers too. This number is shown to an editor as the
        // audience for a page; quietly excluding people whose address bounced would make the figure
        // drift from the list an admin sees on the subscriber screen.
        return _dbContext.PageSubscriptions
            .CountAsync(s => s.PageNodeId == pageNodeId, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountPageFollowersAsync(
        IReadOnlyCollection<Guid> pageNodeIds, CancellationToken cancellationToken = default)
    {
        if (pageNodeIds.Count == 0)
            return new Dictionary<Guid, int>();

        // Suppressed followers count here too, so this figure matches the single-page overload.
        var grouped = await _dbContext.PageSubscriptions
            .Where(s => pageNodeIds.Contains(s.PageNodeId))
            .GroupBy(s => s.PageNodeId)
            .Select(g => new { PageNodeId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var counts = pageNodeIds.Distinct().ToDictionary(id => id, _ => 0);
        foreach (var row in grouped)
            counts[row.PageNodeId] = row.Count;
        return counts;
    }

    public async Task<IReadOnlyList<MailingListDto>> GetListsForEditorAsync(CancellationToken cancellationToken = default)
    {
        var lists = await _dbContext.MailingLists
            .Where(l => l.IsActive)
            .Select(l => new MailingListDto
            {
                Id = l.Id, Key = l.Key, Name = l.Name, Description = l.Description, IsActive = l.IsActive
            })
            .ToListAsync(cancellationToken);

        return lists.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
