using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The person page shows two paged tables: the mailing lists and the followed pages. Each table is
// paged in the database by the CMS:PageLength setting, and each has its own page number.
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberPersonPagingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    // One address on two subscriber rows. The first row is in lists 0, 2, 4 and follows pages 0, 2, 4.
    // The second row is in lists 1, 3 and follows pages 1, 3. Page 4 is deleted.
    private async Task<Guid> SeedPersonAsync()
    {
        var email = $"paging-{_tag}@example.test";
        var rows = new[] { Guid.NewGuid(), Guid.NewGuid() };
        _subscriberIds.AddRange(rows);
        await using var ctx = fixture.CreateContext();
        // One anonymous row and one signed-in row: an address has at most one anonymous row.
        ctx.Subscribers.Add(new Subscriber
        {
            Id = rows[0], EmailNormalised = email, Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = rows[1], EmailNormalised = email, Origin = "SignedIn", UserSub = $"dsi-{rows[1]:N}",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });

        for (var i = 0; i < 5; i++)
        {
            var listId = Guid.NewGuid();
            _listIds.Add(listId);
            ctx.MailingLists.Add(new MailingList
            {
                Id = listId, Key = $"{_tag}-list-{i}", Name = $"{_tag} list {i}", CreatedAtUtc = DateTime.UtcNow
            });

            var pageId = Guid.NewGuid();
            _pageIds.Add(pageId);
            ctx.PageNodes.Add(new PageNode
            {
                Id = pageId, Segment = $"{_tag}-{i}", Path = $"{_tag}-page-{i}", Title = $"{_tag} page {i}",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
                DeletedDate = i == 4 ? DateTime.UtcNow : null
            });
        }

        await ctx.SaveChangesAsync();

        for (var i = 0; i < 5; i++)
        {
            var subscriberId = rows[i % 2];
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = _listIds[i], CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _pageIds[i], CreatedAtUtc = DateTime.UtcNow
            });
        }

        await ctx.SaveChangesAsync();
        return rows[0];
    }

    private async Task<SubscriberPerson> PersonAsync(Guid id, int listsPage, int pagesPage, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        var person = await new SubscriberDirectory(ctx).GetPersonAsync(id, new SubscriberPersonPaging(listsPage, pagesPage, pageSize));
        return person!;
    }

    [Fact]
    public async Task Lists_PageOne_HoldsPageSizeRows_ByName_AndPageTwoTheRest()
    {
        var id = await SeedPersonAsync();

        var first = await PersonAsync(id, 1, 1, 3);
        var second = await PersonAsync(id, 2, 1, 3);

        Assert.Equal([$"{_tag} list 0", $"{_tag} list 1", $"{_tag} list 2"], first.Lists.Items.Select(l => l.ListName));
        Assert.Equal([$"{_tag} list 3", $"{_tag} list 4"], second.Lists.Items.Select(l => l.ListName));
        Assert.Equal(5, first.Lists.Total);
        Assert.Equal(2, first.Lists.TotalPages);
    }

    [Fact]
    public async Task Pages_PageOne_HoldsPageSizeRows_ByTitle_AndPageTwoTheRest_WithTheDeletedPage()
    {
        var id = await SeedPersonAsync();

        var first = await PersonAsync(id, 1, 1, 3);
        var second = await PersonAsync(id, 1, 2, 3);

        Assert.Equal([$"{_tag} page 0", $"{_tag} page 1", $"{_tag} page 2"], first.Pages.Items.Select(p => p.PageTitle));
        Assert.Equal([$"{_tag} page 3", $"{_tag} page 4"], second.Pages.Items.Select(p => p.PageTitle));
        Assert.True(second.Pages.Items[^1].PageDeleted);
        Assert.Equal(5, first.Pages.Total);
    }

    [Fact]
    public async Task EachTable_HasItsOwnPage()
    {
        var id = await SeedPersonAsync();

        var person = await PersonAsync(id, 2, 1, 3);

        Assert.Equal(2, person.Lists.Page);
        Assert.Equal(1, person.Pages.Page);
        Assert.Equal($"{_tag} page 0", person.Pages.Items[0].PageTitle);
    }

    [Fact]
    public async Task APageBeyondTheEnd_ShowsTheLastPage_OfEachTable()
    {
        var id = await SeedPersonAsync();

        var person = await PersonAsync(id, 99, 99, 2);

        Assert.Equal(3, person.Lists.Page);
        Assert.Equal([$"{_tag} list 4"], person.Lists.Items.Select(l => l.ListName));
        Assert.Equal(3, person.Pages.Page);
        Assert.Equal([$"{_tag} page 4"], person.Pages.Items.Select(p => p.PageTitle));
    }

    [Fact]
    public async Task WithoutPaging_ShowsTheFirstPageOfEachTable()
    {
        var id = await SeedPersonAsync();
        await using var ctx = fixture.CreateContext();

        var person = await new SubscriberDirectory(ctx).GetPersonAsync(id);

        Assert.Equal(5, person!.Lists.Items.Count);
        Assert.Equal(5, person.Pages.Items.Count);
        Assert.Equal(1, person.Lists.Page);
    }
}
