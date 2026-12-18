using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The version history page shows two tables: the versions and the template history. The CMS:PageLength
// setting pages each table in the database. A version's state depends on the other versions, so a row
// must show the same state on any page as it does in the full list.
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateVersionPagingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2031, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Now = Start.UtcDateTime;
    private readonly List<Guid> _templateIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailTemplateVersions.Where(v => _templateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplateEvents.Where(e => _templateIds.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _templateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private static EmailTemplateService Sut(PortalDbContext ctx) => new(ctx, timeProvider: new SteppableTimeProvider(Start));

    private async Task<Guid> CreateAsync()
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync(
            $"Paging {Guid.NewGuid():N}"[..30], null, EmailTemplateTriggers.PagePublished, "creator");
        _templateIds.Add(id);
        return id;
    }

    // Five versions. Version 2 is live: it started in the past and has no end. Version 3 started
    // later but its window has ended. Version 4 is scheduled. Version 5 is the draft.
    private async Task<Guid> CreateWithFiveVersionsAsync()
    {
        var id = await CreateAsync();
        (DateTime? From, DateTime? To)[] windows =
        [
            (Now.AddDays(-30), null),
            (Now.AddDays(-20), null),
            (Now.AddDays(-10), Now.AddDays(-5)),
            (Now.AddDays(5), null),
            (null, null)
        ];
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < windows.Length; i++)
        {
            ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(), EmailTemplateId = id, VersionId = i + 1,
                PublishFromUtc = windows[i].From, PublishToUtc = windows[i].To,
                Subject = $"Subject {i + 1}", Body = "Body", CreatedAtUtc = Now.AddDays(-40 + i), CreatedBy = "admin"
            });
        }

        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<EmailTemplateVersionPage> VersionPageAsync(Guid id, int page, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        return await Sut(ctx).GetVersionPageAsync(id, page, pageSize);
    }

    private async Task<AdminListPage<EmailTemplateHistoryEntry>> HistoryPageAsync(Guid id, int page, int pageSize)
    {
        await using var ctx = fixture.CreateContext();
        return await Sut(ctx).GetHistoryPageAsync(id, page, pageSize);
    }

    [Fact]
    public async Task Versions_PageOne_HoldsPageSizeRows_NewestFirst_AndTheLastPageTheRest()
    {
        var id = await CreateWithFiveVersionsAsync();

        var first = await VersionPageAsync(id, 1, 2);
        var last = await VersionPageAsync(id, 3, 2);

        Assert.Equal([5, 4], first.Versions.Items.Select(v => v.VersionId));
        Assert.Equal([1], last.Versions.Items.Select(v => v.VersionId));
        Assert.Equal(5, first.Versions.Total);
        Assert.Equal(3, first.Versions.TotalPages);
    }

    [Fact]
    public async Task Versions_ARowOnPageTwo_HasTheSameStateAsInTheFullList()
    {
        var id = await CreateWithFiveVersionsAsync();
        await using var ctx = fixture.CreateContext();
        var unpaged = await Sut(ctx).GetVersionsAsync(id);

        var second = await VersionPageAsync(id, 2, 2);

        Assert.Equal([3, 2], second.Versions.Items.Select(v => v.VersionId));
        foreach (var row in second.Versions.Items)
        {
            var expected = unpaged.Single(v => v.VersionId == row.VersionId);
            Assert.Equal(expected.IsLive, row.IsLive);
            Assert.Equal(expected.PublishFromUtc, row.PublishFromUtc);
            Assert.Equal(expected.PublishToUtc, row.PublishToUtc);
            Assert.Equal(expected.CanDelete, row.CanDelete);
            Assert.Equal(expected.DeleteBlockedBy, row.DeleteBlockedBy);
        }

        // Version 2 is live, but no row on its own page shows a later window that covers now.
        Assert.True(second.Versions.Items.Single(v => v.VersionId == 2).IsLive);
        // The draft is the highest version of the template, not the highest on this page.
        Assert.Equal(5, second.HighestVersionId);
    }

    [Fact]
    public async Task Versions_APageBeyondTheEnd_ShowsTheLastPage()
    {
        var id = await CreateWithFiveVersionsAsync();

        var result = await VersionPageAsync(id, 99, 2);

        Assert.Equal(3, result.Versions.Page);
        Assert.Equal([1], result.Versions.Items.Select(v => v.VersionId));
    }

    [Fact]
    public async Task Versions_ForATemplateWithNoVersions_IsAnEmptyFirstPage()
    {
        var id = await CreateAsync();

        var result = await VersionPageAsync(id, 3, 2);

        Assert.Empty(result.Versions.Items);
        Assert.Equal(1, result.Versions.Page);
        Assert.Equal(0, result.HighestVersionId);
    }

    private async Task AddEventsAsync(Guid id, int count)
    {
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < count; i++)
        {
            ctx.EmailTemplateEvents.Add(new EmailTemplateEvent
            {
                Id = Guid.NewGuid(), EmailTemplateId = id, OccurredAtUtc = Now.AddMinutes(i + 1),
                Actor = "admin", Action = EmailTemplateEventActions.NameChanged, Detail = $"event {i}"
            });
        }

        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task History_PageOne_HoldsPageSizeRows_NewestFirst_AndPageTwoTheRest()
    {
        var id = await CreateAsync();
        await AddEventsAsync(id, 4);

        // The Created event is older than the four added events, so it is last.
        var first = await HistoryPageAsync(id, 1, 3);
        var second = await HistoryPageAsync(id, 2, 3);

        Assert.Equal(["event 3", "event 2", "event 1"], first.Items.Select(e => e.Detail));
        Assert.Equal(["event 0", null], second.Items.Select(e => e.Detail));
        Assert.Equal(EmailTemplateEventActions.Created, second.Items[^1].Action);
        Assert.Equal(5, first.Total);
        Assert.Equal(2, first.TotalPages);
    }

    [Fact]
    public async Task History_EventsAtTheSameInstant_ShowOnExactlyOnePage()
    {
        var id = await CreateAsync();
        await using (var ctx = fixture.CreateContext())
        {
            for (var i = 0; i < 4; i++)
            {
                ctx.EmailTemplateEvents.Add(new EmailTemplateEvent
                {
                    Id = Guid.NewGuid(), EmailTemplateId = id, OccurredAtUtc = Now.AddDays(1),
                    Action = EmailTemplateEventActions.NameChanged, Detail = $"tie {i}"
                });
            }

            await ctx.SaveChangesAsync();
        }

        var pages = new[] { await HistoryPageAsync(id, 1, 2), await HistoryPageAsync(id, 2, 2), await HistoryPageAsync(id, 3, 2) };
        var shown = pages.SelectMany(p => p.Items).Select(e => e.Detail ?? "created").ToList();

        Assert.Equal(5, shown.Count);
        Assert.Equal(5, shown.Distinct().Count());
    }

    [Fact]
    public async Task History_APageBeyondTheEnd_ShowsTheLastPage()
    {
        var id = await CreateAsync();
        await AddEventsAsync(id, 4);

        var result = await HistoryPageAsync(id, 99, 3);

        Assert.Equal(2, result.Page);
        Assert.Equal(2, result.Items.Count);
    }
}
