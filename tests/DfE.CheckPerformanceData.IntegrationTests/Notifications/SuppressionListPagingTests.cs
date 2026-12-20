using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The suppressed addresses page is paged in the database by the CMS:PageLength setting. The rows
// here are suppressed in the far future, so they come first in the newest-first order.
[Collection(nameof(PostgresCollection))]
public sealed class SuppressionListPagingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Late = new(2099, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private readonly List<Guid> _ids = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => _ids.Contains(s.Id)).ExecuteDeleteAsync();
    }

    // Three rows share one time, so the order needs the id as a tiebreaker.
    private async Task<List<Guid>> SeedAsync()
    {
        var times = new[] { Late.AddMinutes(2), Late, Late, Late };
        await using var ctx = fixture.CreateContext();
        foreach (var at in times)
        {
            var id = Guid.NewGuid();
            _ids.Add(id);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, EmailNormalised = $"pg-{id:N}@school.test", Origin = "Anonymous",
                SuppressedAtUtc = at, SuppressionReason = "permanent-failure"
            });
        }

        await ctx.SaveChangesAsync();
        return [_ids[0], .. _ids.Skip(1).Order()];
    }

    private async Task<Application.Notifications.AdminListPage<Application.Notifications.SuppressedSubscriber>> PageAsync(
        int page, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        return await new SuppressionService(ctx).ListAsync(page, pageSize);
    }

    [Fact]
    public async Task PageOne_HoldsPageSizeRows_AndPageTwoTheNext_NewestFirstThenById()
    {
        var expected = await SeedAsync();
        await using var ctx = fixture.CreateContext();
        var total = await ctx.Subscribers.CountAsync(s => s.SuppressedAtUtc != null);

        var first = await PageAsync(1, 2);
        var second = await PageAsync(2, 2);

        Assert.Equal(expected[..2], first.Items.Select(r => r.SubscriberId));
        Assert.Equal(expected[2..], second.Items.Select(r => r.SubscriberId));
        Assert.Equal(total, first.Total);
    }

    [Fact]
    public async Task PageBeyondTheEnd_ShowsTheLastPage()
    {
        await SeedAsync();

        var last = await PageAsync(int.MaxValue, 3);

        Assert.Equal(last.TotalPages, last.Page);
        Assert.NotEmpty(last.Items);
    }

    [Fact]
    public async Task ADifferentPageSize_GivesADifferentNumberOfPages()
    {
        await SeedAsync();

        var small = await PageAsync(1, 1);
        var large = await PageAsync(1, 1000);

        Assert.Equal(small.Total, small.TotalPages);
        Assert.Equal(1, large.TotalPages);
    }
}
