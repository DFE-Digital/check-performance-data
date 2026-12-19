using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The rules index is paged in the database by the CMS:PageLength setting. Rules have no search, so
// these tests read every page and find their own rows.
public sealed partial class NotificationRuleServiceTests
{
    private async Task<List<Guid>> AddPagedRulesAsync(params string[] names)
    {
        var ids = new List<Guid>();
        var tag = Guid.NewGuid().ToString("N")[..8];
        foreach (var name in names)
        {
            var listKey = await AddListAsync();
            var template = await PublishListTemplateAsync();
            await using var ctx = fixture.CreateContext();
            ids.Add(await CreateListRuleAsync(Sut(ctx), template, listKey, enabled: false, name: $"{tag} {name}"));
        }

        return ids;
    }

    private async Task<Application.Notifications.AdminListPage<Application.Notifications.NotificationRuleView>> RulePageAsync(
        int page, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        return await Sut(ctx).GetPageAsync(page, pageSize);
    }

    [Fact]
    public async Task GetPage_EachPageHoldsPageSizeRows_AndEveryRuleShowsOnce_InOrder()
    {
        var ids = await AddPagedRulesAsync("Charlie", "alpha", "Bravo");
        await using var ctx = fixture.CreateContext();
        var total = await ctx.NotificationRules.CountAsync();

        var first = await RulePageAsync(1, 2);
        var rows = first.Items.ToList();
        for (var p = 2; p <= first.TotalPages; p++)
        {
            rows.AddRange((await RulePageAsync(p, 2)).Items);
        }

        Assert.Equal(total, first.Total);
        Assert.Equal(Math.Min(2, total), first.Items.Count);
        Assert.Equal(total, rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
        Assert.Equal([ids[1], ids[2], ids[0]], rows.Where(r => ids.Contains(r.Id)).Select(r => r.Id));
    }

    [Fact]
    public async Task GetPage_PageBeyondTheEnd_ShowsTheLastPage_AndPageZeroTheFirst()
    {
        await AddPagedRulesAsync("One", "Two");

        var last = await RulePageAsync(int.MaxValue, 1);
        var first = await RulePageAsync(0, 1);

        Assert.Equal(last.TotalPages, last.Page);
        Assert.Single(last.Items);
        Assert.Equal(1, first.Page);
    }

    [Fact]
    public async Task GetPage_ADifferentPageSize_GivesADifferentNumberOfPages()
    {
        await AddPagedRulesAsync("One", "Two");

        var small = await RulePageAsync(1, 1);
        var large = await RulePageAsync(1, 1000);

        Assert.Equal(small.Total, small.TotalPages);
        Assert.Equal(1, large.TotalPages);
        Assert.Equal(large.Total, large.Items.Count);
    }
}
