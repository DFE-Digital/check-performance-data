using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Some multi-row statements lock rows in scan order, not id order (see the class comment of
/// NotificationOutbox). Against the sign-in merge they can deadlock. PostgreSQL then ends one side
/// with 40P01, and that side must run again. These tests make each such path meet a 40P01 once and
/// check that it runs again to the end. The last test runs a stop, settles and sign-in merges at
/// the same time over the same rows.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDeadlockRetryTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"deadlock-{slug}", Title = "Deadlock page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationDigestItems.Where(i => sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // ── One forced 40P01 on each path ───────────────────────────────────────

    [Fact]
    public async Task Stop_RunsAgainAfterADeadlock()
    {
        await FollowerAsync();
        await FollowerAsync();
        var sendId = await EnqueueAsync();
        // The held-change delete comes after the header stamp and the Pending sweep, so the retry
        // must start again from the stamp: the outcome is Stopped, not AlreadyStopped.
        var deadlock = new FailFirstCommandInterceptor("notification_digest_items", PostgresErrorCodes.DeadlockDetected);

        await using var ctx = fixture.CreateRetryingContext(deadlock);
        var outcome = await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");

        Assert.Equal(2, deadlock.Matches);
        Assert.Equal(SendStopResult.Stopped, outcome.Result);
        Assert.Equal(2, outcome.Stopped);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSendRecipients
            .AnyAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    [Fact]
    public async Task Settle_RunsAgainAfterADeadlock()
    {
        await FollowerAsync();
        var sendId = await StrandedSendAsync();
        var deadlock = new FailFirstCommandInterceptor("skip_reason = 'SendCancelled'", PostgresErrorCodes.DeadlockDetected);

        await using var ctx = fixture.CreateRetryingContext(deadlock);
        await new NotificationOutbox(ctx).SettleAsync();

        Assert.Equal(2, deadlock.Matches);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSendRecipients
            .AnyAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    [Fact]
    public async Task SignInMerge_RunsAgainAfterADeadlock()
    {
        var email = Address();
        var anonymousId = await FollowerAsync(email, signedIn: false);
        var signedInId = await FollowerAsync(email, signedIn: true);
        await EnqueueAsync();
        var deadlock = new FailFirstCommandInterceptor("FOR UPDATE OF r", PostgresErrorCodes.DeadlockDetected);

        await using var ctx = fixture.CreateRetryingContext(deadlock);
        var outcome = await Reconciler(ctx).ReconcileAsync(Identity(signedInId, email));

        Assert.Equal(2, deadlock.Matches);
        Assert.Equal(ReconcileOutcome.Merged, outcome);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonymousId));
    }

    [Fact]
    public async Task Erasure_RunsAgainAfterADeadlock()
    {
        var subscriberId = await FollowerAsync();
        var sendId = await EnqueueAsync();
        var deadlock = new FailFirstCommandInterceptor("skip_reason = 'Erased'", PostgresErrorCodes.DeadlockDetected);

        await using var ctx = fixture.CreateRetryingContext(deadlock);
        var result = await new SubscriberErasureService(ctx, TestRateLimiter.For(ctx))
            .EraseAsync(subscriberId, keepBlocked: false, "admin");

        // The later sweep of Sending rows sets the same reason, so it matches too.
        Assert.True(deadlock.Matches > 1, "The erasure did not run again.");
        Assert.Equal(ErasureResult.Erased, result);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Null(row.SubscriberId);
    }

    // ── All three at once ───────────────────────────────────────────────────

    [Fact]
    public async Task StopSettleAndSignInMerges_AtTheSameTime_AllFinish_AndLeaveNoRowWaiting()
    {
        // Each pair is one person: an anonymous row and an account row on one address. Both sends
        // hold rows for both of them. The stop sweeps the first send, the settles sweep the second
        // (already stopped, with its rows put back to Pending), and each merge moves or deletes the
        // pair's rows on both sends. All of them lock the same recipient rows.
        const int pairs = 12;
        var people = new List<(Guid AnonymousId, Guid SignedInId, string Email)>();
        for (var i = 0; i < pairs; i++)
        {
            var email = Address();
            people.Add((await FollowerAsync(email, signedIn: false), await FollowerAsync(email, signedIn: true), email));
        }
        for (var i = 0; i < 20; i++) await FollowerAsync();

        var strandedId = await StrandedSendAsync();
        var liveId = await EnqueueAsync();

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<T> OnStart<T>(Func<PortalDbContext, Task<T>> work)
        {
            await start.Task;
            await using var ctx = fixture.CreateContext();
            return await work(ctx);
        }

        var stop = OnStart(ctx => new NotificationOutbox(ctx).CancelAsync(liveId, "admin"));
        var settles = Enumerable.Range(0, 2)
            .Select(_ => OnStart(ctx => new NotificationOutbox(ctx).SettleAsync()))
            .ToList();
        var merges = people
            .Select(p => OnStart(ctx => Reconciler(ctx).ReconcileAsync(Identity(p.SignedInId, p.Email))))
            .ToList();

        start.SetResult();
        await Task.WhenAll(merges.Cast<Task>().Concat(settles).Append(stop)).WaitAsync(TimeSpan.FromSeconds(120));

        Assert.Equal(SendStopResult.Stopped, (await stop).Result);
        Assert.All(merges, m => Assert.Equal(ReconcileOutcome.Merged, m.Result));

        await using var verify = fixture.CreateContext();
        var sendIds = new[] { strandedId, liveId };
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r =>
            sendIds.Contains(r.NotificationSendId) && r.Status == "Pending"));
        Assert.All(
            await verify.NotificationSends.Where(s => sendIds.Contains(s.Id)).ToListAsync(),
            s => Assert.NotNull(s.CancelledAtUtc));

        var anonymousIds = people.Select(p => p.AnonymousId).ToList();
        Assert.False(await verify.Subscribers.AnyAsync(s => anonymousIds.Contains(s.Id)));
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(r =>
            r.SubscriberId != null && anonymousIds.Contains(r.SubscriberId.Value)));
        foreach (var (_, signedInId, email) in people)
        {
            var only = Assert.Single(await verify.Subscribers.Where(s => s.EmailNormalised == email).ToListAsync());
            Assert.Equal(signedInId, only.Id);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string Address() => $"deadlock-{Guid.NewGuid():N}@school.test";

    private static SubscriberReconciler Reconciler(PortalDbContext ctx) =>
        new(ctx, NullLogger<SubscriberReconciler>.Instance);

    private static SubscriberIdentity Identity(Guid signedInId, string email) => new()
    {
        UserSub = $"dsi-{signedInId:N}", Email = email, DisplayName = "Head Teacher"
    };

    private async Task<Guid> FollowerAsync(string? email = null, bool signedIn = true)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null,
            EmailNormalised = email ?? Address(),
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> EnqueueAsync()
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
    }

    // A stopped send whose rows were put back to Pending after the stop: the shape a settle ends.
    private async Task<Guid> StrandedSendAsync()
    {
        var sendId = await EnqueueAsync();
        await using var ctx = fixture.CreateContext();
        await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Pending")
                .SetProperty(r => r.SkipReason, (string?)null));
        return sendId;
    }
}
