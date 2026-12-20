using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The mailing list and template indexes are paged in the database by the CMS:PageLength setting.
// The service counts, keeps the page between 1 and the last page, and reads that page only.
[Collection(nameof(PostgresCollection))]
public sealed class AdminListPagingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2031, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _templateIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _templateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private async Task AddListsAsync(int count, int closed = 0)
    {
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < count + closed; i++)
        {
            var id = Guid.NewGuid();
            _listIds.Add(id);
            ctx.MailingLists.Add(new MailingList
            {
                Id = id, Key = $"{_tag}-{i:D2}", Name = $"{_tag} list {i:D2}", IsActive = i < count,
                CreatedAtUtc = DateTime.UtcNow, CreatedBy = "test"
            });
        }

        await ctx.SaveChangesAsync();
    }

    private async Task<MailingListIndexResult> ListPageAsync(int page, int pageSize, bool closed = false)
    {
        await using var ctx = fixture.CreateContext();
        return await new MailingListAdminService(ctx, new SteppableTimeProvider(Start))
            .GetIndexAsync(_tag, closed, page, pageSize);
    }

    [Fact]
    public async Task ListIndex_PageOne_HoldsPageSizeRows_AndPageTwoTheRest()
    {
        await AddListsAsync(5);

        var first = await ListPageAsync(1, 3);
        var second = await ListPageAsync(2, 3);

        Assert.Equal([$"{_tag}-00", $"{_tag}-01", $"{_tag}-02"], first.Lists.Items.Select(l => l.Key));
        Assert.Equal([$"{_tag}-03", $"{_tag}-04"], second.Lists.Items.Select(l => l.Key));
        Assert.Equal(5, first.Lists.Total);
        Assert.Equal(2, first.Lists.TotalPages);
        Assert.Equal(2, second.Lists.Page);
    }

    [Fact]
    public async Task ListIndex_FilterAndPage_CountOnlyTheMatchingRows()
    {
        await AddListsAsync(3, closed: 2);

        var open = await ListPageAsync(1, 2);
        var withClosed = await ListPageAsync(2, 2, closed: true);

        Assert.Equal(3, open.Lists.Total);
        Assert.Equal(2, open.Lists.Items.Count);
        Assert.Equal(5, withClosed.Lists.Total);
        Assert.Equal([$"{_tag}-02", $"{_tag}-03"], withClosed.Lists.Items.Select(l => l.Key));
        Assert.True(open.Unfiltered >= 5);
    }

    [Theory]
    [InlineData(99, 3)]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    public async Task ListIndex_PageOutOfRange_ShowsTheNearestPage(int asked, int shown)
    {
        await AddListsAsync(5);

        var result = await ListPageAsync(asked, 2);

        Assert.Equal(shown, result.Lists.Page);
        Assert.NotEmpty(result.Lists.Items);
    }

    [Fact]
    public async Task ListIndex_ADifferentPageSize_GivesADifferentNumberOfPages()
    {
        await AddListsAsync(5);

        Assert.Equal(5, (await ListPageAsync(1, 1)).Lists.TotalPages);
        Assert.Equal(1, (await ListPageAsync(1, 20)).Lists.TotalPages);
        Assert.Equal(5, (await ListPageAsync(1, 20)).Lists.Items.Count);
    }

    [Fact]
    public async Task ListIndex_NoMatches_IsPageOneOfOne()
    {
        var result = await ListPageAsync(3, 20);

        Assert.Empty(result.Lists.Items);
        Assert.Equal(1, result.Lists.Page);
        Assert.Equal(1, result.Lists.TotalPages);
    }

    // ── Templates ────────────────────────────────────────────────────────────
    // Templates have no search, so these tests read every page and find their own rows.

    private async Task<Guid> AddTemplateAsync(string name, bool archived = false)
    {
        var id = Guid.NewGuid();
        _templateIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = id, Key = $"pg-{id:N}"[..30], Name = $"{_tag} {name}",
            ArchivedAtUtc = archived ? DateTime.UtcNow : null, ArchivedBy = archived ? "test" : null,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<AdminListPage<EmailTemplateSummary>> TemplatePageAsync(
        TemplateListFilter filter, int page, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        return await new EmailTemplateService(ctx).GetListAsync(filter, page, pageSize);
    }

    private async Task<List<EmailTemplateSummary>> EveryTemplatePageAsync(TemplateListFilter filter, int pageSize)
    {
        var first = await TemplatePageAsync(filter, 1, pageSize);
        var rows = first.Items.ToList();
        for (var p = 2; p <= first.TotalPages; p++)
        {
            rows.AddRange((await TemplatePageAsync(filter, p, pageSize)).Items);
        }

        return rows;
    }

    [Fact]
    public async Task TemplateIndex_EachPageHoldsPageSizeRows_AndEveryRowShowsOnce_InNameOrder()
    {
        var c = await AddTemplateAsync("Charlie");
        var a = await AddTemplateAsync("alpha");
        var b = await AddTemplateAsync("Bravo");
        await using var ctx = fixture.CreateContext();
        var total = await ctx.EmailTemplates.CountAsync(t => t.ArchivedAtUtc == null);

        var first = await TemplatePageAsync(TemplateListFilter.Active, 1, 2);
        var rows = await EveryTemplatePageAsync(TemplateListFilter.Active, 2);

        Assert.Equal(total, first.Total);
        Assert.Equal(Math.Min(2, total), first.Items.Count);
        Assert.Equal(total, rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
        Assert.Equal([a, b, c], rows.Where(r => _templateIds.Contains(r.Id)).Select(r => r.Id));
    }

    [Fact]
    public async Task TemplateIndex_TheFilterDecidesWhatIsCountedAndPaged()
    {
        var active = await AddTemplateAsync("Kept");
        var archived = await AddTemplateAsync("Put away", archived: true);
        await using var ctx = fixture.CreateContext();
        var archivedTotal = await ctx.EmailTemplates.CountAsync(t => t.ArchivedAtUtc != null);

        var activeRows = await EveryTemplatePageAsync(TemplateListFilter.Active, 3);
        var archivedRows = await EveryTemplatePageAsync(TemplateListFilter.Archived, 3);
        var archivedFirst = await TemplatePageAsync(TemplateListFilter.Archived, 1, 3);

        Assert.Contains(activeRows, r => r.Id == active);
        Assert.DoesNotContain(activeRows, r => r.Id == archived);
        Assert.Contains(archivedRows, r => r.Id == archived && r.IsArchived);
        Assert.Equal(archivedTotal, archivedFirst.Total);
    }

    [Fact]
    public async Task TemplateIndex_PageBeyondTheEnd_ShowsTheLastPage()
    {
        await AddTemplateAsync("Only");

        var last = await TemplatePageAsync(TemplateListFilter.All, int.MaxValue, 2);

        Assert.Equal(last.TotalPages, last.Page);
        Assert.Equal(last.Total - (last.TotalPages - 1) * 2, last.Items.Count);
    }

    [Fact]
    public async Task TemplateIndex_ADifferentPageSize_GivesADifferentNumberOfPages()
    {
        await AddTemplateAsync("One");
        await AddTemplateAsync("Two");

        var small = await TemplatePageAsync(TemplateListFilter.All, 1, 1);
        var large = await TemplatePageAsync(TemplateListFilter.All, 1, 1000);

        Assert.Equal(small.Total, small.TotalPages);
        Assert.Equal(1, large.TotalPages);
        Assert.Equal(large.Total, large.Items.Count);
    }
}
