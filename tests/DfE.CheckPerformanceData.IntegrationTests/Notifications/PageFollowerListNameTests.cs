using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The name of a page's follower list, and the rule that no two lists share a name. Mailing lists
/// and page lists are checked against each other. Each test uses titles and names that carry a
/// unique marker, so rows that other tests leave behind cannot clash.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PageFollowerListNameTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _marker = $"pln{Guid.NewGuid():N}"[..14];
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageFollowerLists.Where(l => _pageIds.Contains(l.PageNodeId)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters()
            .Where(l => _listIds.Contains(l.Id) || l.Key.Contains(_marker)).ExecuteDeleteAsync();
    }

    private static PageFollowerAdminService Pages(PortalDbContext ctx) => new(ctx);
    private static MailingListAdminService Lists(PortalDbContext ctx) => new(ctx);

    private string Title(string suffix) => $"{_marker} {suffix}";

    private async Task<(Guid Id, string Path)> SeedPageAsync(string title, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"pln/{slug}", Title = title,
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
            DeletedDate = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return (id, $"pln/{slug}");
    }

    private async Task<Guid> SeedMailingListAsync(string name, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"pln-{id:N}"[..30], Name = name, IsActive = true, CreatedAtUtc = DateTime.UtcNow,
            DeletedAtUtc = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<PageListName?> NameOf(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        return await Pages(ctx).GetPageListNameAsync(pageId);
    }

    private async Task<PageListNameResult> Rename(Guid pageId, string? name)
    {
        await using var ctx = fixture.CreateContext();
        return await Pages(ctx).SetPageListNameAsync(pageId, name, "admin-sub");
    }

    // Two pages take the same name at the same moment. The loser is told the name is taken, and
    // its refused row and rename audit must not stay tracked for the next save.
    [Fact]
    public async Task Rename_ThatLosesARace_IsADuplicate_AndLeavesNothingTracked()
    {
        var (pageId, _) = await SeedPageAsync(Title("loser"));
        var (otherId, _) = await SeedPageAsync(Title("winner"));
        var name = Title("shared name");
        var race = new RacingWrite<PageFollowerList>(fixture.ConnectionString, row => (
            "INSERT INTO page_follower_lists (page_node_id, name, name_normalised, updated_at_utc) VALUES (@p0, @p1, @p2, now())",
            [otherId, row.Name, row.NameNormalised]));
        await using var ctx = fixture.CreateRetryingContext(race);

        var result = await Pages(ctx).SetPageListNameAsync(pageId, name, "admin-sub");

        Assert.Equal(PageListNameResult.Duplicate, result);
        Assert.DoesNotContain(ctx.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
    }

    // A page rename and a mailing list create that take the same name at the same moment. No
    // index spans the two tables, so only the shared name lock stops both seeing the name free.
    [Fact]
    public async Task APageRenameAndAListCreate_WithTheSameName_AtTheSameMoment_MakeOneName()
    {
        var (pageId, _) = await SeedPageAsync(Title("racing page"));
        var name = Title("contested");
        var meet = new MeetAtCommandInterceptor("btrim(", parties: 2, TimeSpan.FromSeconds(3));
        await using var pageCtx = fixture.CreateRetryingContext(meet);
        await using var listCtx = fixture.CreateRetryingContext(meet);

        async Task RunAsync(Func<Task> write)
        {
            try
            {
                await write();
            }
            catch (Exception ex) when (ex is TimeoutException || ex.InnerException is TimeoutException)
            {
                // The serialised write held the other one back past the meeting point.
            }
        }

        await Task.WhenAll(
            RunAsync(() => Pages(pageCtx).SetPageListNameAsync(pageId, name, "admin-sub")),
            RunAsync(() => Lists(listCtx).CreateAsync($"{_marker}-race", name, null, "admin")));

        await using var verify = fixture.CreateContext();
        var lists = await verify.MailingLists.Where(l => l.Name == name).CountAsync();
        var pages = await verify.PageFollowerLists.Where(l => l.Name == name).CountAsync();
        Assert.Equal(1, lists + pages);
    }

    // ── Reading the name ────────────────────────────────────────────────────

    [Fact]
    public async Task A_page_with_no_stored_name_is_called_Changes_to_its_title()
    {
        var page = await SeedPageAsync(Title("Guidance"));

        var name = await NameOf(page.Id);

        Assert.Equal(new PageListName($"Changes to {Title("Guidance")}", false), name);
    }

    [Fact]
    public async Task The_name_is_null_for_a_page_that_does_not_exist()
    {
        Assert.Null(await NameOf(Guid.NewGuid()));
    }

    [Fact]
    public async Task The_default_gets_the_page_path_when_a_mailing_list_has_that_name()
    {
        var page = await SeedPageAsync(Title("Clash"));
        await SeedMailingListAsync($"  CHANGES TO {Title("Clash").ToUpperInvariant()} ");

        var name = await NameOf(page.Id);

        Assert.Equal(new PageListName($"Changes to {Title("Clash")} (/{page.Path})", false), name);
    }

    [Fact]
    public async Task A_deleted_mailing_list_does_not_push_the_default_onto_the_path()
    {
        var page = await SeedPageAsync(Title("Old list"));
        await SeedMailingListAsync($"Changes to {Title("Old list")}", deleted: true);

        Assert.Equal($"Changes to {Title("Old list")}", (await NameOf(page.Id))!.Name);
    }

    [Fact]
    public async Task Two_live_pages_with_one_title_both_get_their_path()
    {
        var first = await SeedPageAsync(Title("Twin"));
        var second = await SeedPageAsync(Title("Twin"));

        Assert.Equal($"Changes to {Title("Twin")} (/{first.Path})", (await NameOf(first.Id))!.Name);
        Assert.Equal($"Changes to {Title("Twin")} (/{second.Path})", (await NameOf(second.Id))!.Name);
    }

    [Fact]
    public async Task A_deleted_page_with_the_same_title_does_not_push_the_default_onto_the_path()
    {
        var live = await SeedPageAsync(Title("Survivor"));
        await SeedPageAsync(Title("Survivor"), deleted: true);

        Assert.Equal($"Changes to {Title("Survivor")}", (await NameOf(live.Id))!.Name);
    }

    [Fact]
    public async Task The_default_gets_the_page_path_when_another_page_stored_that_name()
    {
        // The other page stores the name first. A page made later with a matching title then
        // cannot use its plain default.
        var other = await SeedPageAsync(Title("Other"));
        Assert.Equal(PageListNameResult.Saved, await Rename(other.Id, $"Changes to {Title("Taken")}"));
        var page = await SeedPageAsync(Title("Taken"));

        Assert.Equal($"Changes to {Title("Taken")} (/{page.Path})", (await NameOf(page.Id))!.Name);
    }

    // ── Setting and clearing ────────────────────────────────────────────────

    [Fact]
    public async Task Setting_a_name_stores_it_trimmed_and_writes_one_audit_entry()
    {
        var page = await SeedPageAsync(Title("Named"));

        var result = await Rename(page.Id, $"  {_marker} KS4 followers  ");

        Assert.Equal(PageListNameResult.Saved, result);
        Assert.Equal(new PageListName($"{_marker} KS4 followers", true), await NameOf(page.Id));

        await using var check = fixture.CreateContext();
        var pageId = page.Id.ToString();
        var audit = Assert.Single(await check.AuditEntries
            .Where(a => a.EntityId == pageId && a.Action == "RenameFollowerList").ToListAsync());
        Assert.Equal("Page", audit.EntityType);
        Assert.Equal("admin-sub", audit.UserId);
        Assert.Contains($"Changes to {Title("Named")}", audit.OldValues);
        Assert.Contains($"{_marker} KS4 followers", audit.NewValues);
    }

    [Fact]
    public async Task Renaming_again_replaces_the_stored_name()
    {
        var page = await SeedPageAsync(Title("Twice"));
        await Rename(page.Id, $"{_marker} first");

        Assert.Equal(PageListNameResult.Saved, await Rename(page.Id, $"{_marker} second"));

        Assert.Equal(new PageListName($"{_marker} second", true), await NameOf(page.Id));
        await using var check = fixture.CreateContext();
        Assert.Equal(1, await check.PageFollowerLists.CountAsync(l => l.PageNodeId == page.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_name_goes_back_to_the_default(string? blank)
    {
        var page = await SeedPageAsync(Title("Cleared"));
        await Rename(page.Id, $"{_marker} custom");

        Assert.Equal(PageListNameResult.Cleared, await Rename(page.Id, blank));

        Assert.Equal(new PageListName($"Changes to {Title("Cleared")}", false), await NameOf(page.Id));
    }

    [Fact]
    public async Task A_name_over_200_characters_is_refused()
    {
        var page = await SeedPageAsync(Title("Long"));

        Assert.Equal(PageListNameResult.TooLong, await Rename(page.Id, new string('x', 201)));
        Assert.False((await NameOf(page.Id))!.IsCustom);
    }

    [Fact]
    public async Task Naming_a_missing_or_deleted_page_is_refused()
    {
        var deleted = await SeedPageAsync(Title("Gone"), deleted: true);

        Assert.Equal(PageListNameResult.PageNotFound, await Rename(Guid.NewGuid(), $"{_marker} x"));
        Assert.Equal(PageListNameResult.PageNotFound, await Rename(deleted.Id, $"{_marker} y"));
    }

    // ── Uniqueness, page side ───────────────────────────────────────────────

    [Fact]
    public async Task A_page_cannot_take_the_name_of_a_live_mailing_list_in_any_case()
    {
        var page = await SeedPageAsync(Title("Wants list name"));
        await SeedMailingListAsync($"{_marker} Newsletter");

        Assert.Equal(PageListNameResult.Duplicate, await Rename(page.Id, $" {_marker} NEWSLETTER "));
        Assert.False((await NameOf(page.Id))!.IsCustom);
    }

    [Fact]
    public async Task A_page_can_take_the_name_of_a_deleted_mailing_list()
    {
        var page = await SeedPageAsync(Title("Reuses"));
        await SeedMailingListAsync($"{_marker} Retired", deleted: true);

        Assert.Equal(PageListNameResult.Saved, await Rename(page.Id, $"{_marker} Retired"));
    }

    [Fact]
    public async Task A_page_cannot_take_a_name_another_page_stored()
    {
        var first = await SeedPageAsync(Title("First"));
        var second = await SeedPageAsync(Title("Second"));
        await Rename(first.Id, $"{_marker} Shared");

        Assert.Equal(PageListNameResult.Duplicate, await Rename(second.Id, $"{_marker} shared"));
    }

    [Fact]
    public async Task A_page_cannot_take_the_default_name_of_another_live_page()
    {
        await SeedPageAsync(Title("Owner"));
        var other = await SeedPageAsync(Title("Thief"));

        Assert.Equal(PageListNameResult.Duplicate, await Rename(other.Id, $"changes to {Title("Owner")}"));
    }

    [Fact]
    public async Task A_page_can_keep_its_own_name_when_saved_again()
    {
        var page = await SeedPageAsync(Title("Same"));
        await Rename(page.Id, $"{_marker} Mine");

        Assert.Equal(PageListNameResult.Saved, await Rename(page.Id, $"{_marker} MINE"));
        Assert.Equal($"{_marker} MINE", (await NameOf(page.Id))!.Name);
    }

    // ── Uniqueness, mailing list side ───────────────────────────────────────

    [Fact]
    public async Task A_name_is_taken_by_a_live_list_a_stored_page_name_or_a_page_default()
    {
        var page = await SeedPageAsync(Title("Followed"));
        var stored = await SeedPageAsync(Title("Stored"));
        await Rename(stored.Id, $"{_marker} Stored name");
        var list = await SeedMailingListAsync($"{_marker} Live list");
        await SeedMailingListAsync($"{_marker} Dead list", deleted: true);

        await using var ctx = fixture.CreateContext();
        var lists = Lists(ctx);
        Assert.True(await lists.IsNameTakenAsync($"{_marker} live LIST"));
        Assert.False(await lists.IsNameTakenAsync($"{_marker} Live list", excludeListId: list));
        Assert.True(await lists.IsNameTakenAsync($"{_marker} stored name"));
        Assert.True(await lists.IsNameTakenAsync($"Changes to {Title("Followed")}"));
        Assert.True(await lists.IsNameTakenAsync($"Changes to {Title("Followed")} (/{page.Path})"));
        Assert.False(await lists.IsNameTakenAsync($"Changes to {Title("Stored")}"));
        Assert.False(await lists.IsNameTakenAsync($"{_marker} Dead list"));
        Assert.False(await lists.IsNameTakenAsync($"{_marker} Free"));
    }

    [Fact]
    public async Task Creating_a_mailing_list_with_a_page_list_name_is_refused()
    {
        var page = await SeedPageAsync(Title("Popular"));
        await Rename(page.Id, $"{_marker} Popular followers");
        await SeedPageAsync(Title("Unnamed"));

        await using var ctx = fixture.CreateContext();
        var lists = Lists(ctx);
        Assert.Null(await lists.CreateAsync($"pln-a-{_marker}", $"{_marker} popular followers", null, "admin"));
        Assert.Null(await lists.CreateAsync($"pln-b-{_marker}", $"Changes to {Title("Unnamed")}", null, "admin"));
        Assert.Equal(0, await ctx.MailingLists.CountAsync(l => l.Key.StartsWith("pln-a-") || l.Key.StartsWith("pln-b-")));
    }

    [Fact]
    public async Task Creating_a_mailing_list_with_the_name_of_another_live_list_is_refused()
    {
        await SeedMailingListAsync($"{_marker} Taken");

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Lists(ctx).CreateAsync($"pln-c-{_marker}", $"{_marker} TAKEN", null, "admin"));
    }

    [Fact]
    public async Task Renaming_a_mailing_list_to_a_page_list_name_is_refused()
    {
        await SeedPageAsync(Title("Watched"));
        var list = await SeedMailingListAsync($"{_marker} Before");

        await using var ctx = fixture.CreateContext();
        var result = await Lists(ctx).UpdateAsync(list, $"Changes to {Title("Watched")}", null, "admin");

        Assert.Equal(MailingListUpdateResult.NameTaken, result);
        await using var check = fixture.CreateContext();
        Assert.Equal($"{_marker} Before", (await check.MailingLists.SingleAsync(l => l.Id == list)).Name);
    }

    [Fact]
    public async Task Saving_a_mailing_list_with_its_unchanged_name_works_even_when_a_duplicate_exists()
    {
        var list = await SeedMailingListAsync($"{_marker} Duplicate");
        await SeedMailingListAsync($"{_marker} Duplicate");

        await using var ctx = fixture.CreateContext();
        var result = await Lists(ctx).UpdateAsync(list, $"{_marker} duplicate", "New description", "admin");

        Assert.Equal(MailingListUpdateResult.Saved, result);
        await using var check = fixture.CreateContext();
        Assert.Equal("New description", (await check.MailingLists.SingleAsync(l => l.Id == list)).Description);
    }

    [Fact]
    public async Task Rename_WithAStaleVersion_IsRefused_AndKeepsTheOtherAdminsName()
    {
        var (pageId, _) = await SeedPageAsync(Title("versioned"));
        await using var read = fixture.CreateContext();
        var loaded = await Pages(read).GetPageListVersionAsync(pageId);
        Assert.Equal(0u, loaded);
        await Rename(pageId, Title("theirs"));

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            Pages(ctx).SetPageListNameAsync(pageId, Title("mine"), "admin-sub", loaded));

        Assert.Equal(new PageListName(Title("theirs"), true), await NameOf(pageId));
    }

    [Fact]
    public async Task Rename_WithTheCurrentVersion_Saves_AndTheVersionMoves()
    {
        var (pageId, _) = await SeedPageAsync(Title("fresh"));
        await Rename(pageId, Title("first"));
        await using var read = fixture.CreateContext();
        var loaded = await Pages(read).GetPageListVersionAsync(pageId);
        Assert.NotEqual(0u, loaded);

        await using var ctx = fixture.CreateContext();
        Assert.Equal(PageListNameResult.Saved, await Pages(ctx).SetPageListNameAsync(pageId, Title("second"), "admin-sub", loaded));

        await using var after = fixture.CreateContext();
        Assert.NotEqual(loaded, await Pages(after).GetPageListVersionAsync(pageId));
    }
}
