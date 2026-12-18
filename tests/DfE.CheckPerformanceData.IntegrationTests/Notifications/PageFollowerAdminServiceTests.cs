using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The admin view of who follows which page, and removing followers. Each test seeds pages whose
/// titles carry a unique marker so the title filter isolates them from rows other tests leave behind.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PageFollowerAdminServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _marker = $"pfa{Guid.NewGuid():N}"[..14];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => e.PageNodeId != null && _pageIds.Contains(e.PageNodeId.Value))
            .ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private static PageFollowerAdminService Sut(PortalDbContext ctx) => new(ctx);

    private async Task<Guid> SeedPageAsync(string titleSuffix, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"pfa-{slug}", Title = $"{_marker} {titleSuffix}",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
            DeletedDate = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedFollowerAsync(Guid pageId, string email, string? displayName = null, DateTime? since = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email, DisplayName = displayName,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId,
            CreatedAtUtc = since ?? DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task FollowAsync(Guid subscriberId, Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    private static string Email(string tag) => $"{tag}-{Guid.NewGuid():N}@example.test";

    [Fact]
    public async Task ListPages_returns_only_pages_with_followers_with_counts_ordered_by_title()
    {
        var b = await SeedPageAsync("B page");
        var a = await SeedPageAsync("A page");
        await SeedPageAsync("C page no followers");
        await SeedFollowerAsync(a, Email("a1"));
        await SeedFollowerAsync(b, Email("b1"));
        await SeedFollowerAsync(b, Email("b2"));

        await using var ctx = fixture.CreateContext();
        var result = await Sut(ctx).ListPagesAsync(_marker, 1, 20);

        Assert.Equal(2, result.Total);
        Assert.Equal([a, b], result.Items.Select(r => r.PageId));
        Assert.Equal([1, 2], result.Items.Select(r => r.FollowerCount));
        Assert.All(result.Items, r => Assert.False(r.PageDeleted));
        Assert.StartsWith("pfa-", result.Items[0].Path);
    }

    [Fact]
    public async Task ListPages_count_matches_the_subscription_reader()
    {
        var p = await SeedPageAsync("Counted");
        await SeedFollowerAsync(p, Email("c1"));
        await SeedFollowerAsync(p, Email("c2"));

        await using var ctx = fixture.CreateContext();
        var row = Assert.Single((await Sut(ctx).ListPagesAsync(_marker, 1, 20)).Items);
        var reader = await new SubscriptionReader(ctx).CountPageFollowersAsync(p);

        Assert.Equal(reader, row.FollowerCount);
        Assert.Equal(2, row.FollowerCount);
    }

    [Fact]
    public async Task ListPages_filter_is_a_case_insensitive_contains_on_the_title()
    {
        var p = await SeedPageAsync("Unique Needle Title");
        await SeedFollowerAsync(p, Email("f1"));
        var other = await SeedPageAsync("Something else");
        await SeedFollowerAsync(other, Email("f2"));

        await using var ctx = fixture.CreateContext();
        var result = await Sut(ctx).ListPagesAsync("nEEdle tit", 1, 20);

        Assert.Equal(p, Assert.Single(result.Items).PageId);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public async Task ListPages_pages_through_results_and_reports_the_overall_total()
    {
        for (var i = 1; i <= 3; i++)
        {
            var p = await SeedPageAsync($"Paged {i}");
            await SeedFollowerAsync(p, Email($"pg{i}"));
        }

        await using var ctx = fixture.CreateContext();
        var second = await Sut(ctx).ListPagesAsync(_marker, 2, 2);

        Assert.Equal(3, second.Total);
        Assert.Equal($"{_marker} Paged 3", Assert.Single(second.Items).Title);
    }

    [Fact]
    public async Task ListPages_a_page_beyond_the_end_shows_the_last_page()
    {
        for (var i = 1; i <= 3; i++)
        {
            var p = await SeedPageAsync($"Clamped {i}");
            await SeedFollowerAsync(p, Email($"cl{i}"));
        }

        await using var ctx = fixture.CreateContext();
        var result = await Sut(ctx).ListPagesAsync(_marker, 9, 2);

        Assert.Equal(2, result.Page);
        Assert.Equal(2, result.TotalPages);
        Assert.Equal($"{_marker} Clamped 3", Assert.Single(result.Items).Title);
    }

    [Fact]
    public async Task ListPages_uses_the_page_size_it_is_given_with_no_upper_limit()
    {
        var p = await SeedPageAsync("Sized");
        await SeedFollowerAsync(p, Email("sz"));

        await using var ctx = fixture.CreateContext();
        var result = await Sut(ctx).ListPagesAsync(_marker, 1, 500);

        Assert.Equal(500, result.PageSize);
    }

    [Fact]
    public async Task ListPages_still_lists_a_soft_deleted_page_and_flags_it()
    {
        var p = await SeedPageAsync("Gone page", deleted: true);
        await SeedFollowerAsync(p, Email("d1"));

        await using var ctx = fixture.CreateContext();
        var row = Assert.Single((await Sut(ctx).ListPagesAsync(_marker, 1, 20)).Items);

        Assert.Equal(p, row.PageId);
        Assert.True(row.PageDeleted);
        Assert.Equal($"{_marker} Gone page", row.Title);
    }

    [Fact]
    public async Task GetPage_returns_title_path_deleted_flag_and_count_or_null()
    {
        var live = await SeedPageAsync("Live");
        var gone = await SeedPageAsync("Gone", deleted: true);
        await SeedFollowerAsync(live, Email("g1"));
        await SeedFollowerAsync(live, Email("g2"));

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var liveInfo = await sut.GetPageAsync(live);
        var goneInfo = await sut.GetPageAsync(gone);

        Assert.NotNull(liveInfo);
        Assert.Equal($"{_marker} Live", liveInfo.Title);
        Assert.False(liveInfo.PageDeleted);
        Assert.Equal(2, liveInfo.FollowerCount);
        Assert.NotNull(goneInfo);
        Assert.True(goneInfo.PageDeleted);
        Assert.Equal(0, goneInfo.FollowerCount);
        Assert.Null(await sut.GetPageAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task GetFollowers_orders_by_email_and_filters_on_email_or_display_name()
    {
        var p = await SeedPageAsync("Followers");
        var zed = await SeedFollowerAsync(p, $"zed-{_marker}@example.test", "Plain Person");
        var amy = await SeedFollowerAsync(p, $"amy-{_marker}@example.test", "Findable Name");
        var since = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var bob = await SeedFollowerAsync(p, $"bob-{_marker}@example.test", null, since);

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var all = await sut.GetFollowersAsync(p, null, 1, 20);
        Assert.Equal(3, all.Total);
        Assert.Equal([amy, bob, zed], all.Items.Select(r => r.SubscriberId));
        Assert.Equal(since, all.Items[1].FollowedSinceUtc);
        Assert.Null(all.Items[1].DisplayName);

        var byEmail = await sut.GetFollowersAsync(p, "BOB-", 1, 20);
        Assert.Equal(bob, Assert.Single(byEmail.Items).SubscriberId);

        var byName = await sut.GetFollowersAsync(p, "findable", 1, 20);
        Assert.Equal(amy, Assert.Single(byName.Items).SubscriberId);
        Assert.Equal(1, byName.Total);
    }

    // A follower who confirmed by email has no DfE Sign-in account. The list says so, and shows the
    // name the person gave on the follow form, if any.
    [Fact]
    public async Task GetFollowers_marks_a_follower_who_is_not_signed_in_and_shows_the_name_they_gave()
    {
        var p = await SeedPageAsync("Anonymous");
        var signedIn = await SeedFollowerAsync(p, $"amy-{_marker}@example.test", "Amy Account");
        var anonymous = Guid.NewGuid();
        _subscriberIds.Add(anonymous);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = anonymous, EmailNormalised = $"bob-{_marker}@example.test", Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            seed.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = anonymous, PageNodeId = p, CreatedAtUtc = DateTime.UtcNow,
                FirstName = "Bob", LastName = "Typed"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        var rows = (await Sut(ctx).GetFollowersAsync(p, null, 1, 20)).Items;

        var amy = Assert.Single(rows, r => r.SubscriberId == signedIn);
        Assert.True(amy.SignedIn);
        Assert.Equal("Amy Account", amy.DisplayName);
        var bob = Assert.Single(rows, r => r.SubscriberId == anonymous);
        Assert.False(bob.SignedIn);
        Assert.Equal("Bob Typed", bob.DisplayName);

        // The name filter finds the typed name too.
        var byTypedName = await Sut(ctx).GetFollowersAsync(p, "typed", 1, 20);
        Assert.Equal(anonymous, Assert.Single(byTypedName.Items).SubscriberId);
    }

    [Fact]
    public async Task GetFollowers_pages_and_only_returns_followers_of_that_page()
    {
        var p = await SeedPageAsync("Mine");
        var other = await SeedPageAsync("Other");
        await SeedFollowerAsync(p, $"a-{_marker}@example.test");
        await SeedFollowerAsync(p, $"b-{_marker}@example.test");
        await SeedFollowerAsync(p, $"c-{_marker}@example.test");
        await SeedFollowerAsync(other, $"x-{_marker}@example.test");

        await using var ctx = fixture.CreateContext();
        var page2 = await Sut(ctx).GetFollowersAsync(p, null, 2, 2);

        Assert.Equal(3, page2.Total);
        Assert.Equal($"c-{_marker}@example.test", Assert.Single(page2.Items).Email);
    }

    [Fact]
    public async Task GetFollowers_a_page_beyond_the_end_shows_the_last_page_and_page_zero_the_first()
    {
        var p = await SeedPageAsync("Clamp");
        await SeedFollowerAsync(p, $"a-{_marker}@example.test");
        await SeedFollowerAsync(p, $"b-{_marker}@example.test");
        await SeedFollowerAsync(p, $"c-{_marker}@example.test");

        await using var ctx = fixture.CreateContext();
        var last = await Sut(ctx).GetFollowersAsync(p, null, 40, 2);
        var first = await Sut(ctx).GetFollowersAsync(p, null, 0, 2);

        Assert.Equal(2, last.Page);
        Assert.Equal($"c-{_marker}@example.test", Assert.Single(last.Items).Email);
        Assert.Equal(1, first.Page);
        Assert.Equal(2, first.Items.Count);
    }

    [Fact]
    public async Task Unsubscribe_removes_only_the_given_ids_on_that_page_and_returns_the_count()
    {
        var p = await SeedPageAsync("Target");
        var other = await SeedPageAsync("Untouched");
        var one = await SeedFollowerAsync(p, Email("u1"));
        var two = await SeedFollowerAsync(p, Email("u2"));
        var keep = await SeedFollowerAsync(p, Email("u3"));
        await FollowAsync(one, other);

        await using var ctx = fixture.CreateContext();
        var removed = await Sut(ctx).UnsubscribeAsync(p, [one, two], "admin-sub");

        Assert.Equal(2, removed);
        await using var check = fixture.CreateContext();
        Assert.Equal([keep], await check.PageSubscriptions.Where(s => s.PageNodeId == p)
            .Select(s => s.SubscriberId).ToListAsync());
        Assert.True(await check.PageSubscriptions.AnyAsync(s => s.PageNodeId == other && s.SubscriberId == one));
    }

    [Fact]
    public async Task Unsubscribe_writes_Removed_events_with_the_admin_source_and_one_audit_entry_without_addresses()
    {
        var p = await SeedPageAsync("Audited");
        var one = await SeedFollowerAsync(p, Email("audit"));
        var two = await SeedFollowerAsync(p, Email("audit2"));

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).UnsubscribeAsync(p, [one, two], "admin-sub");

        await using var check = fixture.CreateContext();
        var events = await check.SubscriptionEvents
            .Where(e => e.PageNodeId == p && e.Kind == "Removed").ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal("Page", e.Target);
            Assert.Equal(SubscriptionEventSources.Admin, e.Source);
        });
        Assert.Equal(new[] { one, two }.Order(), events.Select(e => e.SubscriberId!.Value).Order());

        var pageId = p.ToString();
        var audit = Assert.Single(await check.AuditEntries
            .Where(a => a.Action == "UnsubscribeFollowers" && a.EntityId == pageId).ToListAsync());
        Assert.Equal("admin-sub", audit.UserId);
        Assert.Contains("\"removed\":2", audit.NewValues);
        Assert.DoesNotContain("@", audit.NewValues);
    }

    [Fact]
    public async Task Unsubscribe_ignores_ids_that_are_not_following_and_writes_nothing_for_them()
    {
        var p = await SeedPageAsync("Ignore");
        var follower = await SeedFollowerAsync(p, Email("i1"));
        var stranger = await SeedFollowerAsync(await SeedPageAsync("Elsewhere"), Email("i2"));

        await using var ctx = fixture.CreateContext();
        var removed = await Sut(ctx).UnsubscribeAsync(p, [follower, stranger, Guid.NewGuid()], "admin-sub");

        Assert.Equal(1, removed);
        await using var check = fixture.CreateContext();
        Assert.Single(await check.SubscriptionEvents
            .Where(e => e.PageNodeId == p && e.Kind == "Removed").ToListAsync());
        Assert.True(await check.PageSubscriptions.AnyAsync(s => s.SubscriberId == stranger));
    }

    [Fact]
    public async Task Unsubscribe_with_nothing_to_remove_returns_zero_and_writes_no_audit_entry()
    {
        var p = await SeedPageAsync("Empty");

        await using var ctx = fixture.CreateContext();
        var removed = await Sut(ctx).UnsubscribeAsync(p, [Guid.NewGuid()], "admin-sub");

        Assert.Equal(0, removed);
        var pageId = p.ToString();
        await using var check = fixture.CreateContext();
        Assert.False(await check.AuditEntries.AnyAsync(a => a.Action == "UnsubscribeFollowers" && a.EntityId == pageId));
    }

    private async Task<Guid> ConfirmLinkAsync(Guid subscriberId, Guid? pageNodeId = null, Guid? mailingListId = null)
    {
        await using var ctx = fixture.CreateContext();
        var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
            subscriberId, SubscriberTokenScope.ConfirmAddress, pageNodeId: pageNodeId, mailingListId: mailingListId);
        var hash = SubscriberTokenService.HashForLookup(token);
        return await ctx.SubscriberTokens.Where(t => t.TokenHash == hash).Select(t => t.Id).SingleAsync();
    }

    private async Task<bool> IsRevokedAsync(Guid tokenId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.Where(t => t.Id == tokenId).Select(t => t.RevokedAtUtc != null).SingleAsync();
    }

    [Fact]
    public async Task Unsubscribe_revokes_the_removed_followers_confirm_link_for_that_page_only()
    {
        var p = await SeedPageAsync("Revoke");
        var other = await SeedPageAsync("Other");
        var removed = await SeedFollowerAsync(p, Email("removed"));
        var kept = await SeedFollowerAsync(p, Email("kept"));
        var removedLink = await ConfirmLinkAsync(removed, pageNodeId: p);
        var otherPageLink = await ConfirmLinkAsync(removed, pageNodeId: other);
        var keptLink = await ConfirmLinkAsync(kept, pageNodeId: p);
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).UnsubscribeAsync(p, [removed], "admin-sub");
        }

        Assert.True(await IsRevokedAsync(removedLink));
        Assert.False(await IsRevokedAsync(otherPageLink));
        Assert.False(await IsRevokedAsync(keptLink));
    }
}
