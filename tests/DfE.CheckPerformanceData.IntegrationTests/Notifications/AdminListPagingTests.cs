using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The mailing list and template indexes show one page at a time. The service filters, counts and
// cuts the page, so the controller holds none of it.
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

    private async Task AddListAsync(string key, string name, bool active = true)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"{_tag}-{key}", Name = $"{_tag} {name}", IsActive = active,
            CreatedAtUtc = DateTime.UtcNow, CreatedBy = "test"
        });
        await ctx.SaveChangesAsync();
    }

    private MailingListAdminService Lists(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        new(ctx, new SteppableTimeProvider(Start));

    [Fact]
    public async Task ListIndex_HidesClosedLists_UnlessAsked_AndCountsBothWays()
    {
        await AddListAsync("open", "Open");
        await AddListAsync("shut", "Shut", active: false);
        await using var ctx = fixture.CreateContext();

        var open = await Lists(ctx).GetIndexPageAsync(_tag, includeClosed: false, 1, 50);
        var all = await Lists(ctx).GetIndexPageAsync(_tag, includeClosed: true, 1, 50);

        Assert.Equal([$"{_tag}-open"], open.Items.Select(l => l.Key));
        Assert.Equal(1, open.Total);
        Assert.Equal(2, all.Total);
        Assert.True(all.Unfiltered >= 2);
    }

    [Theory]
    [InlineData("ALPHA")]
    [InlineData("alpha")]
    [InlineData("  Alpha  ")]
    public async Task ListIndex_SearchMatchesTheNameOrTheKey_IgnoringCaseAndSpaces(string search)
    {
        await AddListAsync("one", "Alpha group");
        await AddListAsync("alpha-two", "Beta group");
        await AddListAsync("three", "Gamma");
        await using var ctx = fixture.CreateContext();

        var page = await Lists(ctx).GetIndexPageAsync(search, false, 1, 50);

        // The name carries the tag, the key carries it too, so only the two Alpha rows match.
        Assert.Contains(page.Items, l => l.Key == $"{_tag}-one");
        Assert.Contains(page.Items, l => l.Key == $"{_tag}-alpha-two");
        Assert.DoesNotContain(page.Items, l => l.Key == $"{_tag}-three");
    }

    [Fact]
    public async Task ListIndex_CutsPagesInNameOrder_AndClampsAPageBeyondTheLast()
    {
        await AddListAsync("c", "Charlie");
        await AddListAsync("a", "Alpha");
        await AddListAsync("b", "bravo");
        await using var ctx = fixture.CreateContext();
        var sut = Lists(ctx);

        var first = await sut.GetIndexPageAsync(_tag, false, 1, 2);
        var beyond = await sut.GetIndexPageAsync(_tag, false, 99, 2);

        Assert.Equal([$"{_tag}-a", $"{_tag}-b"], first.Items.Select(l => l.Key));
        Assert.Equal(2, first.TotalPages);
        Assert.Equal(2, beyond.Page);
        Assert.Equal([$"{_tag}-c"], beyond.Items.Select(l => l.Key));
    }

    [Fact]
    public async Task ExportFileName_UsesTheServicesClock()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Equal("mailing-list-news-20310501-090000.csv", Lists(ctx).ExportFileName("news"));
    }

    [Fact]
    public async Task TemplateListPage_CutsTheFilteredList_AndKeepsTheTotal()
    {
        for (var i = 0; i < 3; i++)
        {
            var id = Guid.NewGuid();
            _templateIds.Add(id);
            await using var seed = fixture.CreateContext();
            seed.EmailTemplates.Add(new EmailTemplate
            {
                Id = id, Key = $"pg-{_tag}-{i}", Name = $"{_tag} template {i}",
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var everything = await sut.GetListAsync(TemplateListFilter.All);

        var second = await sut.GetListPageAsync(TemplateListFilter.All, 2, 2);

        Assert.Equal(everything.Count, second.Total);
        Assert.Equal(2, second.Page);
        Assert.Equal(everything.Skip(2).Take(2).Select(t => t.Id), second.Items.Select(t => t.Id));
    }
}

// A details form saved from an older load is refused, in the statement that would write it.
[Collection(nameof(PostgresCollection))]
public sealed class DetailsVersionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private Guid _listId;
    private Guid _templateId;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => l.Id == _listId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
    }

    private async Task SeedAsync()
    {
        _listId = Guid.NewGuid();
        _templateId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = $"v-{_tag}", Name = $"{_tag} list", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow, CreatedBy = "test"
        });
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = $"v-{_tag}", Name = $"{_tag} template",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ListUpdate_WithAStaleVersion_IsRefused_AndWithTheFreshOneSaves()
    {
        await SeedAsync();
        await using var read = fixture.CreateContext();
        var loaded = await new MailingListAdminService(read, new SteppableTimeProvider(DateTimeOffset.UtcNow)).GetRowVersionAsync(_listId);
        await using var other = fixture.CreateContext();
        await new MailingListAdminService(other, new SteppableTimeProvider(DateTimeOffset.UtcNow))
            .UpdateAsync(_listId, $"{_tag} theirs", null, "other", NameCollection.None, loaded);

        await using var ctx = fixture.CreateContext();
        var sut = new MailingListAdminService(ctx, new SteppableTimeProvider(DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            sut.UpdateAsync(_listId, $"{_tag} mine", null, "me", NameCollection.None, loaded));

        await using var again = fixture.CreateContext();
        var svc = new MailingListAdminService(again, new SteppableTimeProvider(DateTimeOffset.UtcNow));
        var fresh = await svc.GetRowVersionAsync(_listId);
        Assert.NotEqual(loaded, fresh);
        Assert.Equal(MailingListUpdateResult.Saved,
            await svc.UpdateAsync(_listId, $"{_tag} mine", null, "me", NameCollection.None, fresh));
    }

    [Fact]
    public async Task TemplateDetails_WithAStaleVersion_IsRefused_AndKeepsTheOtherAdminsName()
    {
        await SeedAsync();
        await using var read = fixture.CreateContext();
        var loaded = await new EmailTemplateService(read).GetRowVersionAsync(_templateId);
        await using var other = fixture.CreateContext();
        Assert.True(await new EmailTemplateService(other).UpdateDetailsAsync(_templateId, $"{_tag} theirs", null, "other", loaded));

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            new EmailTemplateService(ctx).UpdateDetailsAsync(_templateId, $"{_tag} mine", null, "me", loaded));

        await using var check = fixture.CreateContext();
        Assert.Equal($"{_tag} theirs", (await check.EmailTemplates.SingleAsync(t => t.Id == _templateId)).Name);
    }
}
