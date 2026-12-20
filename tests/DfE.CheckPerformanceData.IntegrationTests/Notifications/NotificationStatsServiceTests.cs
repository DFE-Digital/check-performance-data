using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Runs against its own Postgres container (<see cref="NotificationStatsCollection"/>) because
/// statistics are global aggregates: an exact-zero or exact-count assertion is untestable on a
/// database shared with every other notification test class.
/// </summary>
[Collection(nameof(NotificationStatsCollection))]
public sealed class NotificationStatsServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync("""
            TRUNCATE subscription_events, notification_send_recipients, notification_sends,
                page_subscriptions, list_subscriptions, subscriber_tokens, mailing_lists,
                subscribers, "PageNodeVersions", "PageNodes"
            RESTART IDENTITY CASCADE
            """);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static NotificationStatsService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now) =>
        new(ctx, new SteppableTimeProvider(new DateTimeOffset(now, TimeSpan.Zero)));

    [Fact]
    public async Task OnAnEmptyDatabase_EveryTileIsZero()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(0, tiles.Subscribers);
        Assert.Equal(0, tiles.PageWatches);
        Assert.Equal(0, tiles.ListMemberships);
        Assert.Equal(0, tiles.SendsLast30Days);
        Assert.Equal(0, tiles.EmailsSentLast30Days);
        Assert.Equal(0, tiles.DeliveryLast30Days.Attempted);
        Assert.Equal(0d, tiles.DeliveryLast30Days.RatePercent);
        Assert.Equal(0, tiles.Suppressed);
        Assert.Equal(0, tiles.UnsubscribesLast30Days);
    }

    [Fact]
    public async Task OnAnEmptyDatabase_EverySeriesHasBucketsOfZero()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var window = NotificationStatsWindow.Resolve("90d", null, null, now);
        var sut = Sut(ctx, now);

        var trend = await sut.GetSubscriptionTrendAsync(window);
        var joinsLeaves = await sut.GetJoinsAndLeavesAsync(window);
        var emails = await sut.GetEmailsSentAsync(window);
        var delivery = await sut.GetDeliveryOutcomesAsync(window);
        var rates = await sut.GetUnsubscribeRatesAsync(window, 50);

        Assert.True(trend.Count >= 13);
        Assert.All(trend, p => { Assert.Equal(0, p.PageWatches); Assert.Equal(0, p.ListMemberships); });
        Assert.True(joinsLeaves.Count >= 13);
        Assert.All(joinsLeaves, p => { Assert.Equal(0, p.Joins); Assert.Equal(0, p.Leaves); });
        Assert.True(emails.Count >= 13);
        Assert.All(emails, b => Assert.Equal(0, b.SearchCount));
        Assert.True(delivery.Count >= 13);
        Assert.Empty(rates);
    }

    [Fact]
    public async Task Subscribers_CountsPeopleNotSubscriptions()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var personA = await SubscriberAsync(ctx, signedIn: true);
        var pageOne = await PageAsync(ctx);
        var pageTwo = await PageAsync(ctx);
        var listOne = await ListAsync(ctx);
        var listTwo = await ListAsync(ctx);
        await WatchAsync(ctx, personA, pageOne, now);
        await WatchAsync(ctx, personA, pageTwo, now);
        await JoinAsync(ctx, personA, listOne, now);

        var personB = await SubscriberAsync(ctx, signedIn: true);
        await JoinAsync(ctx, personB, listTwo, now);

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(2, tiles.Subscribers);
        Assert.Equal(2, tiles.PageWatches);
        Assert.Equal(2, tiles.ListMemberships);
    }

    [Fact]
    public async Task SendsAndEmails_CountOnlyTheLast30Days()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var sub = await SubscriberAsync(ctx, signedIn: true);

        var inWindow = await SendAsync(ctx, page, now.AddDays(-5));
        await RecipientAsync(ctx, inWindow, sub, "Sent", "delivered", now.AddDays(-5));

        var outOfWindow = await SendAsync(ctx, page, now.AddDays(-40));
        await RecipientAsync(ctx, outOfWindow, sub, "Sent", "delivered", now.AddDays(-31));

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(1, tiles.SendsLast30Days);
        Assert.Equal(1, tiles.EmailsSentLast30Days);
    }

    [Fact]
    public async Task DeliveryTile_SplitsDeliveredFailedUnknown_AndSumsToAttempted()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-2));

        for (var i = 0; i < 3; i++)
        {
            var s = await SubscriberAsync(ctx, signedIn: true);
            await RecipientAsync(ctx, send, s, "Sent", "delivered", now.AddDays(-2));
        }
        var permanent = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, permanent, "Failed", "permanent-failure", null);
        var failedNoStatus = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, failedNoStatus, "Failed", null, null);
        for (var i = 0; i < 2; i++)
        {
            var s = await SubscriberAsync(ctx, signedIn: true);
            await RecipientAsync(ctx, send, s, "Sent", null, now.AddDays(-2));
        }
        for (var i = 0; i < 4; i++)
        {
            var s = await SubscriberAsync(ctx, signedIn: true);
            await RecipientAsync(ctx, send, s, "Pending", null, null);
        }
        var skipped = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, skipped, "Skipped", null, null);

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(3, tiles.DeliveryLast30Days.Delivered);
        Assert.Equal(2, tiles.DeliveryLast30Days.Failed);
        Assert.Equal(2, tiles.DeliveryLast30Days.Unknown);
        Assert.Equal(7, tiles.DeliveryLast30Days.Attempted);
        Assert.True(Math.Abs(tiles.DeliveryLast30Days.RatePercent - (300d / 7)) < 0.05);
    }

    [Fact]
    public async Task Suppressed_CountsDistinctAddresses_NotRows()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var email = $"shared-{Guid.NewGuid():N}@school.test";

        // Two rows sharing the same suppressed address must count once, address-level.
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
            Origin = "SignedIn", CreatedAtUtc = now, SuppressedAtUtc = now, SuppressionReason = "permanent-failure"
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = null, EmailNormalised = email,
            Origin = "Anonymous", CreatedAtUtc = now, SuppressedAtUtc = now, SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(1, tiles.Suppressed);
    }

    [Fact]
    public async Task Unsubscribes_ExcludeMerges()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sub = await SubscriberAsync(ctx, signedIn: true);

        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-3));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "merge", now.AddDays(-3));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-45));

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(1, tiles.UnsubscribesLast30Days);
    }

    [Fact]
    public async Task ErasureRemovals_AreNotUnsubscribes_OnTheTile()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sub = await SubscriberAsync(ctx, signedIn: true);

        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-3));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "erasure", now.AddDays(-3));

        var tiles = await Sut(ctx, now).GetTilesAsync();

        Assert.Equal(1, tiles.UnsubscribesLast30Days);
    }

    [Fact]
    public async Task ErasureRemovals_AreNotLeaves_OnTheJoinsAndLeavesChart()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sub = await SubscriberAsync(ctx, signedIn: true);
        var window = NotificationStatsWindow.Resolve("30d", null, null, now);

        await RawEventAsync(ctx, "Added", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "erasure", now.AddDays(-10));

        var points = await Sut(ctx, now).GetJoinsAndLeavesAsync(window);

        Assert.Equal(1, points.Sum(p => p.Joins));
        Assert.Equal(1, points.Sum(p => p.Leaves));
    }

    [Fact]
    public async Task JoinsAndLeaves_ExcludeMerges()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sub = await SubscriberAsync(ctx, signedIn: true);
        var window = NotificationStatsWindow.Resolve("30d", null, null, now);

        await RawEventAsync(ctx, "Added", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Added", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "merge", now.AddDays(-10));

        var points = await Sut(ctx, now).GetJoinsAndLeavesAsync(window);

        Assert.Equal(2, points.Sum(p => p.Joins));
        Assert.Equal(1, points.Sum(p => p.Leaves));
    }

    [Fact]
    public async Task JoinsAndLeaves_PlacesEachEventInItsOwnDayBucket_NotJustTheOverallSum()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sub = await SubscriberAsync(ctx, signedIn: true);

        await RawEventAsync(ctx, "Added", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Added", "Page", sub, null, "user", now.AddDays(-10));
        await RawEventAsync(ctx, "Removed", "Page", sub, null, "user", now.AddDays(-3));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var points = await Sut(ctx, now).GetJoinsAndLeavesAsync(window);

        var day10 = points.Single(p => p.BucketStartUtc.Date == now.AddDays(-10).Date);
        var day3 = points.Single(p => p.BucketStartUtc.Date == now.AddDays(-3).Date);
        Assert.Equal(2, day10.Joins);
        Assert.Equal(0, day10.Leaves);
        Assert.Equal(0, day3.Joins);
        Assert.Equal(1, day3.Leaves);
        Assert.All(points.Where(p => p != day10 && p != day3), p =>
        {
            Assert.Equal(0, p.Joins);
            Assert.Equal(0, p.Leaves);
        });
    }

    [Fact]
    public async Task JoinsAndLeaves_MonthBuckets_AlignToUtc_EvenWhenTheSessionTimeZoneIsNotUtc()
    {
        await using var ctx = fixture.CreateContext();

        // Keep one physical connection open for the whole test: NotificationStatsService opens
        // and closes its own connection per read whenever it finds one already closed, which
        // would otherwise return this session to the pool (and drop the SET below) between the
        // seeded writes and the read under test.
        await ctx.Database.OpenConnectionAsync();
        await ctx.Database.ExecuteSqlRawAsync("SET TIME ZONE 'Europe/London'");

        var sub = await SubscriberAsync(ctx, signedIn: true);

        // Thirteen consecutive UTC month starts, spanning just over a year so the window always
        // crosses both Europe/London daylight-saving transitions regardless of when the test runs.
        var thisMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var fromUtc = thisMonth.AddMonths(-6);
        var toUtc = fromUtc.AddMonths(13);

        for (var i = 0; i < 13; i++)
        {
            await RawEventAsync(ctx, "Added", "Page", sub, null, "user", fromUtc.AddMonths(i));
        }

        var window = new NotificationStatsWindow(fromUtc, toUtc, "custom", VolumeBucketSize.Month);
        var points = await Sut(ctx, DateTime.UtcNow).GetJoinsAndLeavesAsync(window);

        Assert.Equal(13, points.Count);
        Assert.All(points, p => Assert.Equal(
            new DateTime(p.BucketStartUtc.Year, p.BucketStartUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            p.BucketStartUtc));
        Assert.All(points, p => Assert.Equal(1, p.Joins));
    }

    [Fact]
    public async Task SubscriptionTrend_EndsAtTheLiveCount()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var subA = await SubscriberAsync(ctx, signedIn: true);
        var subB = await SubscriberAsync(ctx, signedIn: true);
        await WatchAsync(ctx, subA, page, now.AddDays(-20));
        await WatchAsync(ctx, subB, page, now.AddDays(-5));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var trend = await Sut(ctx, now).GetSubscriptionTrendAsync(window);

        Assert.Equal(2, trend[^1].PageWatches);
    }

    [Fact]
    public async Task SubscriptionTrend_ReconstructsTheFullPerBucketSeries_SteppingBackThroughEvents()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var subA = await SubscriberAsync(ctx, signedIn: true);
        var subB = await SubscriberAsync(ctx, signedIn: true);

        // Two joins that stay, plus a leave recorded directly (see RawEventAsync's own comment):
        // the live count only reflects the two joins, so the reconstruction must step back through
        // all three events to land on the right level at every bucket in between, not just at the
        // most recent one.
        await WatchAsync(ctx, subA, page, now.AddDays(-25));
        await WatchAsync(ctx, subB, page, now.AddDays(-20));
        await RawEventAsync(ctx, "Removed", "Page", subA, page, "user", now.AddDays(-5));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var trend = await Sut(ctx, now).GetSubscriptionTrendAsync(window);

        // currentTotal (live page_subscriptions rows) = 2; walking back from "now":
        //   after day -5's removal (inclusive):            2
        //   between day -20's join and day -5's removal:   3
        //   between day -25's join and day -20's join:      2
        //   before day -25's join:                          1
        int ExpectedAt(int daysAgo) => daysAgo switch
        {
            <= 5 => 2,
            > 5 and <= 20 => 3,
            > 20 and <= 25 => 2,
            _ => 1
        };

        foreach (var point in trend)
        {
            var daysAgo = (now.Date - point.BucketStartUtc.Date).Days;
            Assert.True(daysAgo >= 0, "A bucket should never be in the future.");
            Assert.Equal(ExpectedAt(daysAgo), point.PageWatches);
        }
    }

    [Fact]
    public async Task SubscriptionTrend_AccountsForEventsAfterACustomWindow()
    {
        // The live count reflects everything that has ever happened, including a join after a
        // custom window's own end — the tail read is what walks that back off again so every
        // bucket inside the window shows the count as it stood at the time, not today's.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var subA = await SubscriberAsync(ctx, signedIn: true);
        var subB = await SubscriberAsync(ctx, signedIn: true);
        await WatchAsync(ctx, subA, page, now.AddDays(-25));
        // Joins after the window's own end (day -10): must not be visible at any bucket inside it,
        // even though the live count includes it.
        await WatchAsync(ctx, subB, page, now.AddDays(-2));

        var window = NotificationStatsWindow.Resolve("custom", now.AddDays(-30).Date, now.AddDays(-10).Date, now);
        var trend = await Sut(ctx, now).GetSubscriptionTrendAsync(window);

        Assert.NotEmpty(trend);
        foreach (var point in trend)
        {
            var daysAgo = (now.Date - point.BucketStartUtc.Date).Days;
            Assert.Equal(daysAgo <= 25 ? 1 : 0, point.PageWatches);
        }
    }

    [Fact]
    public async Task EmailsSent_BucketsBySentTime()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-5));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, sub, "Sent", "delivered", now.AddDays(-5));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var buckets = await Sut(ctx, now).GetEmailsSentAsync(window);

        Assert.Equal(1, buckets.Sum(b => b.SearchCount));
    }

    [Fact]
    public async Task EmailsSent_CountsAnonymisedRecipients()
    {
        // Erasing a subscriber nulls the recipient's subscriber_id; the email still went out, so
        // the volume chart must keep counting it.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-5));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, sub, "Sent", "delivered", now.AddDays(-5));
        await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == send)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.SubscriberId, (Guid?)null));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var buckets = await Sut(ctx, now).GetEmailsSentAsync(window);

        Assert.Equal(1, buckets.Sum(b => b.SearchCount));
    }

    [Fact]
    public async Task DeliveryOutcomes_BucketBySendCreation_AndClassify()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-3));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, sub, "Sent", "delivered", now.AddDays(-3));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var points = await Sut(ctx, now).GetDeliveryOutcomesAsync(window);

        var total = points.Sum(p => p.Counts.GetValueOrDefault(DeliveryOutcome.Delivered));
        Assert.Equal(1, total);
    }

    [Fact]
    public async Task UnsubscribeRate_CountsOnlyThatPageWithin72Hours()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var otherPage = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-10));
        var sentAt = now.AddDays(-10);

        var a = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, a, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", a, page, "user", sentAt.AddHours(2)); // counts

        var b = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, b, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", b, page, "user", sentAt.AddHours(80)); // too late

        var c = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, c, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "List", c, null, "user", sentAt.AddHours(1)); // unrelated list

        var d = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, d, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", d, page, "merge", sentAt.AddHours(1)); // merge

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, 50);

        var row = Assert.Single(rates);
        Assert.Equal(4, row.Recipients);
        Assert.Equal(1, row.Unsubscribed);
        Assert.True(Math.Abs(row.RatePercent - 25d) < 0.01);
    }

    [Fact]
    public async Task UnsubscribeRate_CountsAnAnonymousUnsubscribe_EvenAfterTheSubscriberSignsInAndMerges()
    {
        var now = DateTime.UtcNow;
        var sentAt = now.AddDays(-10);
        var email = $"merge-{Guid.NewGuid():N}@school.test";
        var userSub = $"dsi-{Guid.NewGuid():N}";
        var anonId = Guid.NewGuid();

        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, sentAt);

        ctx.Subscribers.Add(new Subscriber
        {
            Id = anonId, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = userSub, EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        await RecipientAsync(ctx, send, anonId, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", anonId, page, "user", sentAt.AddHours(2));

        // The same person now signs in with that address: the anonymous row is merged away.
        await using (var merge = fixture.CreateContext())
        {
            await new SubscriberReconciler(merge, NullLogger<SubscriberReconciler>.Instance)
                .ReconcileAsync(new SubscriberIdentity
                {
                    UserSub = userSub, Email = email, DisplayName = "Head Teacher",
                    OrganisationName = "Test School", Ukprn = "10001234"
                });
        }

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonId));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(verify, now).GetUnsubscribeRatesAsync(window, 50);

        var row = Assert.Single(rates);
        Assert.Equal(1, row.Recipients);
        Assert.Equal(1, row.Unsubscribed);
    }

    [Fact]
    public async Task ErasureRemovals_DoNotCountAgainstASendsUnsubscribeRate()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-10));
        var sentAt = now.AddDays(-10);

        var a = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, a, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", a, page, "user", sentAt.AddHours(2)); // counts

        var b = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, b, "Sent", "delivered", sentAt);
        await RawEventAsync(ctx, "Removed", "Page", b, page, "erasure", sentAt.AddHours(1)); // erasure

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, 50);

        var row = Assert.Single(rates);
        Assert.Equal(2, row.Recipients);
        Assert.Equal(1, row.Unsubscribed);
    }

    [Fact]
    public async Task UnsubscribeRate_MarksARecentSendAsStillCounting()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var recent = await SendAsync(ctx, page, now.AddDays(-1));
        var old = await SendAsync(ctx, page, now.AddDays(-4));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, recent, sub, "Sent", "delivered", now.AddDays(-1));
        var sub2 = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, old, sub2, "Sent", "delivered", now.AddDays(-4));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, 50);

        var recentRow = rates.Single(r => r.SendId == recent);
        var oldRow = rates.Single(r => r.SendId == old);
        Assert.True(recentRow.WindowOpen);
        Assert.False(oldRow.WindowOpen);
    }

    [Fact]
    public async Task UnsubscribeRate_ASendWithNoRecipientRows_DoesNotStealALimitSlotFromAnOlderSend()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);

        // The newest send has no recipient rows at all — every recipient row removed along with
        // its subscriber — and must not occupy the one slot `limit` allows, or the older send with
        // real recipients never gets picked up.
        await SendAsync(ctx, page, now.AddHours(-1));

        var older = await SendAsync(ctx, page, now.AddHours(-2));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, older, sub, "Sent", "delivered", now.AddHours(-2));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, limit: 1);

        var row = Assert.Single(rates);
        Assert.Equal(older, row.SendId);
        Assert.Equal(1, row.Recipients);
    }

    // The rate is about leaving a followed page, so only page announcements are measured. A newer
    // list welcome or summary must not take the slot `limit` allows and push the announcement out.
    [Fact]
    public async Task UnsubscribeRate_OnlyCountsPageAnnouncements_SoOtherKindsDoNotTakeTheLimit()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var sub = await SubscriberAsync(ctx, signedIn: true);

        var announcement = await SendAsync(ctx, page, now.AddHours(-3));
        await RecipientAsync(ctx, announcement, sub, "Sent", "delivered", now.AddHours(-3));

        foreach (var kind in new[] { NotificationSendKinds.ListWelcome, NotificationSendKinds.DailyDigest })
        {
            var other = Guid.NewGuid();
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = other, Kind = kind, PageNodeId = null, Subject = "Not a page announcement",
                CreatedAtUtc = now.AddHours(-1), RecipientCount = 1
            });
            await ctx.SaveChangesAsync();
            await RecipientAsync(ctx, other, sub, "Sent", "delivered", now.AddHours(-1));
        }

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, limit: 1);

        var row = Assert.Single(rates);
        Assert.Equal(announcement, row.SendId);
    }

    [Fact]
    public async Task UnsubscribeRate_WindowOpen_FollowsWhenRecipientsWereSent_NotWhenTheSendWasCreated()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);

        // Created well outside the 72-hour window, but a slow drain only just finished sending it
        // — still counting, even though the send row itself is old.
        var slowDrain = await SendAsync(ctx, page, now.AddHours(-100));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, slowDrain, sub, "Sent", "delivered", now.AddHours(-1));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, 50);

        var row = Assert.Single(rates);
        Assert.True(row.WindowOpen);
    }

    [Fact]
    public async Task UnsubscribeRate_WithNoSentRecipients_IsZeroNotNaN()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddDays(-2));
        var sub = await SubscriberAsync(ctx, signedIn: true);
        await RecipientAsync(ctx, send, sub, "Pending", null, null);

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rates = await Sut(ctx, now).GetUnsubscribeRatesAsync(window, 50);

        var row = Assert.Single(rates);
        Assert.Equal(0, row.Recipients);
        Assert.Equal(0d, row.RatePercent);
        Assert.False(double.IsNaN(row.RatePercent));
    }

    [Fact]
    public async Task MostWatchedPages_IncludesDeletedPages_OrderedByWatchers()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var popular = await PageAsync(ctx);
        var quiet = await PageAsync(ctx);
        var deleted = await PageAsync(ctx, deleted: true);

        for (var i = 0; i < 3; i++) await WatchAsync(ctx, await SubscriberAsync(ctx, true), popular, now);
        await WatchAsync(ctx, await SubscriberAsync(ctx, true), quiet, now);
        for (var i = 0; i < 2; i++) await WatchAsync(ctx, await SubscriberAsync(ctx, true), deleted, now);

        var rows = await Sut(ctx, now).GetMostWatchedPagesAsync(10);

        Assert.Equal(popular, rows[0].PageNodeId);
        Assert.Equal(3, rows[0].Watchers);
        Assert.Contains(rows, r => r.PageNodeId == deleted && r.IsDeleted);
    }

    [Fact]
    public async Task LargestLists_CountsMembersAndRecentJoiners()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var big = await ListAsync(ctx);
        var small = await ListAsync(ctx);

        await JoinAsync(ctx, await SubscriberAsync(ctx, true), big, now.AddDays(-40));
        await JoinAsync(ctx, await SubscriberAsync(ctx, true), big, now.AddDays(-5));
        await JoinAsync(ctx, await SubscriberAsync(ctx, true), small, now.AddDays(-40));

        var rows = await Sut(ctx, now).GetLargestListsAsync(10);

        Assert.Equal(big, rows[0].Id);
        Assert.Equal(2, rows[0].Members);
        Assert.Equal(1, rows[0].JoinedLast30Days);
    }

    [Fact]
    public async Task RecentSends_NewestFirst_WithDeliveryBreakdown()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var older = await SendAsync(ctx, page, now.AddDays(-5));
        var newer = await SendAsync(ctx, page, now.AddDays(-1));
        var sub = await SubscriberAsync(ctx, true);
        await RecipientAsync(ctx, newer, sub, "Sent", "delivered", now.AddDays(-1));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        Assert.Equal(newer, rows[0].SendId);
        Assert.Equal(older, rows[1].SendId);
        Assert.Equal(1, rows[0].Delivery.Delivered);
    }

    // Once the recipient purge has run, a send's counts are gone, not zero. The read model says
    // which sends were purged, and the latest purged send in the window, so the page can say
    // "data no longer held" instead of showing 0.
    [Fact]
    public async Task RecentSends_MarkASendWhoseRecipientsWerePurged()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var purged = await SendAsync(ctx, page, now.AddDays(-20));
        var kept = await SendAsync(ctx, page, now.AddDays(-2));
        await ctx.NotificationSends.Where(s => s.Id == purged).ExecuteUpdateAsync(
            set => set.SetProperty(s => s.RecipientsPurgedAtUtc, now.AddDays(-1)));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        Assert.True(rows.Single(r => r.SendId == purged).RecipientsPurged);
        Assert.False(rows.Single(r => r.SendId == kept).RecipientsPurged);
    }

    [Fact]
    public async Task RecipientDataPurgedBefore_IsTheLatestPurgedSendInTheWindow()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var older = await SendAsync(ctx, page, now.AddDays(-25));
        var newer = await SendAsync(ctx, page, now.AddDays(-15));
        await SendAsync(ctx, page, now.AddDays(-2));
        var outside = await SendAsync(ctx, page, now.AddDays(-60));
        await ctx.NotificationSends.Where(s => s.Id == older || s.Id == newer || s.Id == outside)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RecipientsPurgedAtUtc, now.AddDays(-1)));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var marker = await Sut(ctx, now).GetRecipientDataPurgedBeforeAsync(window);

        Assert.NotNull(marker);
        Assert.Equal(now.AddDays(-15), marker!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task RecipientDataPurgedBefore_IsNull_WhenNothingInTheWindowWasPurged()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        await SendAsync(ctx, page, now.AddDays(-2));
        var outside = await SendAsync(ctx, page, now.AddDays(-60));
        await ctx.NotificationSends.Where(s => s.Id == outside)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RecipientsPurgedAtUtc, now.AddDays(-1)));

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);

        Assert.Null(await Sut(ctx, now).GetRecipientDataPurgedBeforeAsync(window));
    }

    [Fact]
    public async Task RecentSends_CountsSendingRowsAsInFlight_SeparatelyFromPending()
    {
        // The send history screen calls a row "Sending" once any recipient is in flight, so this
        // read has to keep the two apart too, or the two screens disagree about the same send.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddHours(-1));
        var waiting = await SubscriberAsync(ctx, true);
        var sending = await SubscriberAsync(ctx, true);
        await RecipientAsync(ctx, send, waiting, "Pending", null, null);
        await RecipientAsync(ctx, send, sending, "Sending", null, null);

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        var row = rows.Single(r => r.SendId == send);
        Assert.Equal(1, row.Pending);
        Assert.Equal(1, row.InFlight);
    }

    [Fact]
    public async Task RecentSends_ExcludesDuplicateAddressRowsFromSkipped()
    {
        // A duplicate-address row was never going to be sent — the send history screen (via
        // NotificationSendHistory) already excludes it from both "processed" and "skipped", so
        // this read has to agree, or the two screens disagree about the same send.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddHours(-1));
        var sent = await SubscriberAsync(ctx, true);
        var duplicate = await SubscriberAsync(ctx, true);
        var genuinelySkipped = await SubscriberAsync(ctx, true);
        await RecipientAsync(ctx, send, sent, "Sent", "delivered", now);
        await RecipientAsync(ctx, send, duplicate, "Skipped", null, null, skipReason: "DuplicateAddress");
        await RecipientAsync(ctx, send, genuinelySkipped, "Skipped", null, null, skipReason: "ListClosed");

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        var row = rows.Single(r => r.SendId == send);
        Assert.Equal(1, row.Skipped);
    }

    [Fact]
    public async Task Skipped_ExcludesHeldForDigest()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx);
        var send = await SendAsync(ctx, page, now.AddHours(-1));
        var held = await SubscriberAsync(ctx, true);
        var skipped = await SubscriberAsync(ctx, true);
        await RecipientAsync(ctx, send, held, "Skipped", null, null, skipReason: NotificationRecipientStates.HeldForDigest);
        await RecipientAsync(ctx, send, skipped, "Skipped", null, null, skipReason: "Suppressed");

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        var row = rows.Single(r => r.SendId == send);
        Assert.Equal(1, row.Skipped);
        Assert.Equal(1, row.Held);
    }

    [Fact]
    public async Task RecentSends_IncludeDigestSends()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriber = await SubscriberAsync(ctx, true);
        var send = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = send, Kind = "DailyDigest", PageNodeId = null, Subject = "Your daily summary",
            CreatedAtUtc = now.AddHours(-1), RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        await RecipientAsync(ctx, send, subscriber, "Sent", "delivered", now);

        var window = NotificationStatsWindow.Resolve("30d", null, null, now);
        var rows = await Sut(ctx, now).GetRecentSendsAsync(window, 10);

        var row = rows.Single(r => r.SendId == send);
        Assert.Equal("DailyDigest", row.Kind);
        Assert.Null(row.PageNodeId);
        Assert.Equal(1, row.Delivery.Delivered);
    }

    [Fact]
    public async Task StalePages_ListsNeverPublishedOldAndDeleted_NotRecent()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var stale = await PageAsync(ctx, lastPublished: now.AddDays(-200));
        var fresh = await PageAsync(ctx, lastPublished: now.AddDays(-100));
        var neverPublished = await PageAsync(ctx);
        var deleted = await PageAsync(ctx, deleted: true, lastPublished: now.AddDays(-500));

        foreach (var page in new[] { stale, fresh, neverPublished, deleted })
        {
            await WatchAsync(ctx, await SubscriberAsync(ctx, true), page, now);
        }

        var rows = await Sut(ctx, now).GetStaleWatchedPagesAsync(20);
        var ids = rows.Select(r => r.PageNodeId).ToList();

        Assert.Contains(stale, ids);
        Assert.Contains(neverPublished, ids);
        Assert.Contains(deleted, ids);
        Assert.DoesNotContain(fresh, ids);
    }

    // ── Seeding helpers ─────────────────────────────────────────────────────

    private static async Task<Guid> SubscriberAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, bool signedIn)
    {
        var id = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id,
            UserSub = signedIn ? $"dsi-{id:N}" : null,
            EmailNormalised = $"stats-{id:N}@school.test",
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> PageAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        bool deleted = false, DateTime? lastPublished = null)
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"stats-{slug}", Title = "Stats test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
            DeletedDate = deleted ? DateTime.UtcNow : null
        });

        if (lastPublished is { } published)
        {
            ctx.PageNodeVersions.Add(new PageNodeVersion
            {
                Id = Guid.NewGuid(), PageNodeId = id, VersionId = 1, IsCurrent = true,
                PublishFrom = published, Content = "{}", BodyPlainText = string.Empty,
                CreatedDate = published, UpdatedDate = published
            });
        }

        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> ListAsync(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
    {
        var id = Guid.NewGuid();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"stats-{id:N}"[..30], Name = "Stats test list",
            IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task WatchAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        Guid subscriberId, Guid pageId, DateTime createdAt)
    {
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = createdAt
        });
        await ctx.SaveChangesAsync();
    }

    private static async Task JoinAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        Guid subscriberId, Guid listId, DateTime createdAt)
    {
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = createdAt
        });
        await ctx.SaveChangesAsync();
    }

    private static async Task<Guid> SendAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, Guid pageId, DateTime createdAt)
    {
        var id = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", PageNodeId = pageId, Subject = "A page changed",
            CreatedAtUtc = createdAt, RecipientCount = 0
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task RecipientAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        Guid sendId, Guid subscriberId, string status, string? deliveryStatus, DateTime? sentAt,
        string? skipReason = null)
    {
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = status, DeliveryStatus = deliveryStatus, SentAtUtc = sentAt,
            CreatedAtUtc = sentAt ?? DateTime.UtcNow, SkipReason = skipReason
        });
        await ctx.SaveChangesAsync();
    }

    // Bypasses the triggers deliberately: simulates a leave that happened in the past, which the
    // real system only ever produces via an insert/delete on page_subscriptions / list_subscriptions
    // (already covered by SubscriptionEventTriggerTests). This is a stats-service test, not a
    // trigger test, so events are written directly.
    private static async Task RawEventAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        string kind, string target, Guid subscriberId, Guid? pageId, string source, DateTime occurredAt)
    {
        ctx.SubscriptionEvents.Add(new SubscriptionEvent
        {
            Kind = kind, Target = target, SubscriberId = subscriberId, PageNodeId = pageId,
            Source = source, OccurredAtUtc = occurredAt
        });
        await ctx.SaveChangesAsync();
    }
}
