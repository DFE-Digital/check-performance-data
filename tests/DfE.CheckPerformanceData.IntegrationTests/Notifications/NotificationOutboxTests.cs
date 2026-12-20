using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The durable fan-out. The properties worth pinning are the ones the in-process dispatcher could
/// not offer: a claimed row cannot be claimed twice, a restart loses nothing, and the record of who
/// was reached survives the crash that interrupted the send.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationOutboxTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"outbox-{slug}", Title = "Outbox page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        var listSendIds = await ctx.NotificationSends
            .Where(s => s.MailingListId != null && _listIds.Contains(s.MailingListId.Value)).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => listSendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => listSendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private NotificationOutbox Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private NotificationOutbox Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, TimeProvider clock) => new(ctx, clock);

    // The claim and the mark-* calls are raw SQL and ExecuteUpdate, both of which bypass EF's
    // change tracker. Asserting through the same context would read the stale tracked instance and
    // report a failure that is not there — so every verification goes through a fresh context.
    private DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext Fresh() => fixture.CreateContext();

    // The lease and the rate window use the database clock, so a test moves time for them by
    // ageing the claim stamps of this class's rows. The pod clock (TimeProvider) still drives the
    // back-off, the pause and the time budget.
    private async Task AgeClaimsAsync(TimeSpan by, Guid? recipientId = null)
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends.Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId) && r.ClaimedAtUtc != null
                && (recipientId == null || r.Id == recipientId))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ClaimedAtUtc, r => r.ClaimedAtUtc!.Value - by));
    }

    // Rows other test classes claimed in the last minute share the rate window. Moved an hour back
    // so a rate test starts with the whole budget.
    private async Task ClearTheRateWindowAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync(
            "UPDATE notification_send_recipients SET claimed_at_utc = claimed_at_utc - interval '1 hour' " +
            "WHERE claimed_at_utc > now() - interval '2 minutes'");
    }

    // A stamp from the database clock: close to real time, whatever the pod clock says.
    private static void AssertDatabaseTime(DateTime? stamped) =>
        Assert.Equal(DateTime.UtcNow, stamped!.Value, TimeSpan.FromSeconds(30));

    // Every earlier test here only cares about which rows a claim took, not the throttle. A
    // ceiling far above anything a test seeds keeps their meaning unchanged.
    private static async Task<IReadOnlyList<ClaimedRecipient>> ClaimAsync(NotificationOutbox sut, int n) =>
        (await sut.ClaimAsync(n, int.MaxValue)).Recipients;

    private async Task<Guid> FollowerAsync(
        bool confirmed = true, bool suppressed = false, string? email = null, bool signedIn = true)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null,
            EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null,
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // ── Waiting emails: what the sending switch and the backlog check count ─

    [Fact]
    public async Task Waiting_CountsPendingAndSendingRows_OfSendsThatAreNotStopped()
    {
        var liveSend = Guid.NewGuid();
        var stoppedSend = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = liveSend, Kind = "PageChange", PageNodeId = _pageId, Subject = "Changed",
                CreatedAtUtc = DateTime.UtcNow, RecipientCount = 4
            });
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = stoppedSend, Kind = "PageChange", PageNodeId = _pageId, Subject = "Stopped",
                CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1, CancelledAtUtc = DateTime.UtcNow
            });
            foreach (var (sendId, status) in new[]
                     {
                         (liveSend, "Pending"), (liveSend, "Sending"), (liveSend, "Sent"), (liveSend, "Failed"),
                         (stoppedSend, "Pending")
                     })
            {
                // One row for each person in a send, as the outbox's unique index requires.
                seed.NotificationSendRecipients.Add(new NotificationSendRecipient
                {
                    Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = await FollowerAsync(),
                    Status = status, CreatedAtUtc = DateTime.UtcNow
                });
            }
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        // Counted over this test's own sends: other tests share the outbox.
        var waiting = await OutboxBacklog.Waiting(ctx.NotificationSendRecipients)
            .CountAsync(r => r.NotificationSendId == liveSend || r.NotificationSendId == stoppedSend);

        Assert.Equal(2, waiting);
        Assert.True(await Sut(ctx).CountWaitingAsync() >= 2);
    }

    // ── Notify unavailable: no attempt spent, a time budget, a pause ───────

    private async Task<(NotificationOutbox Sut, ClaimedRecipient Claimed, Guid SendId)> ClaimOneAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, TimeProvider clock)
    {
        await FollowerAsync();
        var sut = Sut(ctx, clock);
        var sendId = (await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
        var claimed = Assert.Single(await ClaimAsync(sut, 10));
        return (sut, claimed, sendId);
    }

    [Fact]
    public async Task Claim_ReturnsTheSendKind()
    {
        await using var ctx = fixture.CreateContext();
        var (_, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);

        Assert.Equal("PageChanged", claimed.Kind);
    }

    [Fact]
    public async Task Claim_ListSend_ReportsStillSubscribedFromTheListMembership()
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        await using (var seed = fixture.CreateContext())
        {
            seed.MailingLists.Add(new MailingList
            {
                Id = listId, Key = $"oc-{listId:N}"[..16], Name = "Outbox list", IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        // One person still on the list, one who left after the welcome was queued.
        var member = await FollowerAsync(email: $"member-{Guid.NewGuid():N}@school.test");
        var leaver = await FollowerAsync(email: $"leaver-{Guid.NewGuid():N}@school.test");
        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = member, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            foreach (var subscriberId in new[] { member, leaver })
            {
                var sendId = Guid.NewGuid();
                ctx.NotificationSends.Add(new NotificationSend
                {
                    Id = sendId, Kind = "ListWelcome", MailingListId = listId, Subject = "Joined",
                    CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
                });
                ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
                {
                    Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                    Status = "Pending", CreatedAtUtc = DateTime.UtcNow
                });
            }
            await ctx.SaveChangesAsync();
        }
        await using var claimCtx = fixture.CreateContext();

        var claimed = (await ClaimAsync(Sut(claimCtx), 10)).Where(c => c.MailingListId == listId).ToList();

        Assert.Equal(2, claimed.Count);
        Assert.All(claimed, c => Assert.Equal("ListWelcome", c.Kind));
        Assert.True(claimed.Single(c => c.SubscriberId == member).StillFollowing);
        Assert.False(claimed.Single(c => c.SubscriberId == leaver).StillFollowing);
    }

    [Fact]
    public async Task MarkUnavailable_SpendsNoAttempt_StampsTheFirstFailure_AndBacksOff()
    {
        var now = DateTimeOffset.UtcNow;
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, sendId) = await ClaimOneAsync(ctx, new SteppableTimeProvider(now));

        Assert.True(await sut.MarkUnavailableAsync(claimed, "Status code 503", sendId.ToString()));

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Equal(now.UtcDateTime, row.FirstFailedAtUtc!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(now.UtcDateTime.AddMinutes(1), row.NextAttemptAtUtc!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    [Fact]
    public async Task MarkUnavailable_OnAStoppedSend_RecordsTheRowAsNotSent()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, sendId) = await ClaimOneAsync(ctx, TimeProvider.System);
        await sut.CancelAsync(sendId, "admin");

        await sut.MarkUnavailableAsync(claimed, "Status code 503", null);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
    }

    // The stamp starts the 72-hour budget for a row that got no clear answer. Once the email is
    // sent the budget has done its work, so a later re-queue must not start from an old stamp.
    [Fact]
    public async Task MarkSent_ClearsTheTimeBudgetStamp()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);
        await ctx.NotificationSendRecipients.Where(r => r.Id == claimed.RecipientId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.FirstFailedAtUtc, DateTime.UtcNow.AddHours(-30)));

        await sut.MarkSentAsync(claimed, "notify-1", mocked: false);

        await using var verify = Fresh();
        Assert.Null((await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).FirstFailedAtUtc);
    }

    // The recheck renews the lease. The stamp is a timestamptz, so it must not depend on the time
    // zone of the session: a session that is not in UTC stored a time hours away from now, and the
    // row looked expired (or never expired).
    [Fact]
    public async Task Recheck_StampsTheClaimTimeAsNow_WhateverTheSessionTimeZone()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.OpenConnectionAsync();
        await ctx.Database.ExecuteSqlRawAsync("SET TIME ZONE 'Etc/GMT-5'");
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);

        await sut.RecheckAsync(claimed);

        var stamp = await ctx.Database
            .SqlQuery<DateTime>($"""SELECT claimed_at_utc AT TIME ZONE 'UTC' AS "Value" FROM notification_send_recipients WHERE id = {claimed.RecipientId}""")
            .SingleAsync();
        Assert.InRange((DateTime.UtcNow - stamp).TotalSeconds, -30, 30);
    }

    [Fact]
    public async Task MarkUnavailable_AfterTheClaimWasLost_ChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);
        await sut.MarkSentAsync(claimed, "notify-1", mocked: false);

        Assert.False(await sut.MarkUnavailableAsync(claimed, "Status code 503", null));
        await using var verify = Fresh();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).Status);
    }

    [Fact]
    public async Task Release_GivesTheRowBack_WithNoAttemptSpent()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);

        await sut.ReleaseAsync([claimed]);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.UnconfirmedClientReference);
        Assert.Null(row.FirstFailedAtUtc);
        Assert.Single(await ClaimAsync(sut, 10));
    }

    // The dead worker may have sent it, so the released row must still ask Notify first.
    [Fact]
    public async Task Release_OfAReclaimedRow_KeepsTheSendIdAsItsReference()
    {
        await FollowerAsync();
        var now = DateTimeOffset.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new SteppableTimeProvider(now));
        var sendId = (await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, now.UtcDateTime.AddMinutes(-11)));
        var claimed = Assert.Single(await ClaimAsync(sut, 10));
        Assert.True(claimed.Reclaimed);

        await sut.ReleaseAsync([claimed]);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    [Fact]
    public async Task Release_AfterTheClaimWasLost_ChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);
        await sut.MarkSentAsync(claimed, "notify-1", mocked: false);

        await sut.ReleaseAsync([claimed]);

        await using var verify = Fresh();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).Status);
    }

    // ── Pods whose clocks differ ───────────────────────────────────────────

    // Two replicas can disagree about the time. The lease and the rate window use the database
    // clock, so a pod's own clock cannot make it take a live row or skip the rate limit.
    [Fact]
    public async Task Claim_ByAPodWhoseClockIsAhead_DoesNotTakeARowClaimedJustNow()
    {
        await using var ctx = fixture.CreateContext();
        var (_, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);

        await using var other = Fresh();
        var ahead = new SteppableTimeProvider(DateTimeOffset.UtcNow.AddMinutes(15));
        Assert.DoesNotContain(await ClaimAsync(Sut(other, ahead), 10), r => r.RecipientId == claimed.RecipientId);
    }

    [Fact]
    public async Task Claim_ByAPodWhoseClockIsBehind_StillTakesARowPastItsLease()
    {
        await using var ctx = fixture.CreateContext();
        var (_, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);
        await AgeClaimsAsync(NotificationOutbox.SendingLease + TimeSpan.FromMinutes(1));

        await using var other = Fresh();
        var behind = new SteppableTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-15));
        Assert.Contains(await ClaimAsync(Sut(other, behind), 10), r => r.RecipientId == claimed.RecipientId);
    }

    [Fact]
    public async Task Claim_ByAPodWhoseClockIsAhead_StillCountsTheSendsOfTheLastMinute()
    {
        const int limit = 10;
        for (var i = 0; i < 20; i++) await FollowerAsync();
        await ClearTheRateWindowAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var sut = Sut(ctx, TimeProvider.System);
            await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            Assert.Equal(limit, (await sut.ClaimAsync(10, limit)).Recipients.Count);
        }

        await using var other = Fresh();
        var ahead = new SteppableTimeProvider(DateTimeOffset.UtcNow.AddMinutes(2));
        Assert.Empty((await Sut(other, ahead).ClaimAsync(10, limit)).Recipients);
    }

    // ── Renewing a claim just before the send ──────────────────────────────

    [Fact]
    public async Task RenewClaim_StartsAFullLeaseFromNow_SoAnotherWorkerCannotTakeTheRow()
    {
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, clock);

        await AgeClaimsAsync(TimeSpan.FromMinutes(8));
        Assert.True(await sut.RenewClaimAsync(claimed));

        await using (var verify = Fresh())
        {
            var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
            Assert.Equal("Sending", row.Status);
            Assert.Equal(1, row.Attempts);
            AssertDatabaseTime(row.ClaimedAtUtc);
        }

        // Eleven minutes after the claim, but three after the renewal: the lease still holds.
        await AgeClaimsAsync(TimeSpan.FromMinutes(3));
        await using var other = Fresh();
        Assert.DoesNotContain(await ClaimAsync(Sut(other, clock), 10), r => r.RecipientId == claimed.RecipientId);
        Assert.True(await sut.MarkSentAsync(claimed, "notify-1", mocked: false));
    }

    [Fact]
    public async Task RenewClaim_AfterAnotherWorkerReclaimedTheRow_ChangesNothing()
    {
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, clock);

        await AgeClaimsAsync(TimeSpan.FromMinutes(11));
        await using var other = Fresh();
        var reclaimed = Assert.Single(
            await ClaimAsync(Sut(other, clock), 10), r => r.RecipientId == claimed.RecipientId);
        DateTime? reclaimedAt;
        await using (var before = Fresh())
        {
            reclaimedAt = (await before.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).ClaimedAtUtc;
        }

        Assert.False(await sut.RenewClaimAsync(claimed));

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal(reclaimedAt, row.ClaimedAtUtc);
        Assert.True(await Sut(other, clock).RenewClaimAsync(reclaimed));
    }

    [Fact]
    public async Task RenewClaim_OfARowThatIsNoLongerSending_ChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var (sut, claimed, _) = await ClaimOneAsync(ctx, TimeProvider.System);
        await sut.ReleaseAsync([claimed]);

        Assert.False(await sut.RenewClaimAsync(claimed));

        await using var verify = Fresh();
        Assert.Equal("Pending", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).Status);
    }

    // The attempt count goes down as well as up: a retry sets it back to zero, so a later claim can
    // give the row the same count that an old, lost claim had. The old claim must not match it.
    [Fact]
    public async Task AClaimLostBeforeARetry_DoesNotMatchTheClaimAfterIt_EvenWithTheSameAttemptCount()
    {
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using var ctx = fixture.CreateContext();
        var (sut, lost, sendId) = await ClaimOneAsync(ctx, clock);

        await AgeClaimsAsync(TimeSpan.FromMinutes(11));
        await using var other = Fresh();
        var reclaimed = Assert.Single(await ClaimAsync(Sut(other, clock), 10), r => r.RecipientId == lost.RecipientId);
        await Sut(other, clock).MarkFailedAsync(reclaimed, "Status code 400", retryable: false);
        await Sut(other, clock).RetryFailedAsync(sendId, "admin");
        var current = Assert.Single(await ClaimAsync(Sut(other, clock), 10), r => r.RecipientId == lost.RecipientId);
        Assert.Equal(lost.Attempts, current.Attempts);

        Assert.False(await sut.RenewClaimAsync(lost));
        Assert.False(await sut.MarkSentAsync(lost, "notify-stale", mocked: false));

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == lost.RecipientId);
        Assert.Equal("Sending", row.Status);
        Assert.Null(row.NotifyMessageId);
    }

    [Fact]
    public async Task Pause_HoldsTheOutboxForBothWorkers_UntilItEnds()
    {
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        try
        {
            await using var ctx = fixture.CreateContext();
            await Sut(ctx, clock).PauseAsync(OutboxPauseReason.NotifyUnavailable);

            await using var other = fixture.CreateContext();
            Assert.True(await Sut(other, clock).IsPausedAsync());
            clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));
            Assert.False(await Sut(other, clock).IsPausedAsync());
        }
        finally
        {
            await ClearPauseAsync();
        }
    }

    [Fact]
    public async Task Pause_ForARejectedKey_IsLonger_AndAShorterPauseDoesNotCutItShort()
    {
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        try
        {
            await using var ctx = fixture.CreateContext();
            var sut = Sut(ctx, clock);
            await sut.PauseAsync(OutboxPauseReason.KeyRejected);
            await sut.PauseAsync(OutboxPauseReason.NotifyUnavailable);

            clock.Advance(TimeSpan.FromMinutes(14));
            Assert.True(await sut.IsPausedAsync());
            clock.Advance(TimeSpan.FromMinutes(1).Add(TimeSpan.FromSeconds(1)));
            Assert.False(await sut.IsPausedAsync());
        }
        finally
        {
            await ClearPauseAsync();
        }
    }

    private async Task ClearPauseAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
    }

    // Notify keeps an email for seven days. The budget must end before that, so a "not found"
    // from Notify is still true when a row resumes.
    [Fact]
    public void TheTimeBudget_EndsBeforeNotifyForgetsTheEmail() =>
        Assert.True(NotificationOutbox.TimeBudget < TimeSpan.FromDays(7));

    // ── Retry the failed emails of a send ───────────────────────────────────

    private async Task<(Guid SendId, Guid FailedId)> SeedSendWithAFailedRowAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
    {
        await FollowerAsync();
        await FollowerAsync();
        var sut = Sut(ctx);
        var sendId = (await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
        var claimed = await ClaimAsync(sut, 10);
        await sut.MarkSentAsync(claimed[0], "notify-1", mocked: false);
        await sut.MarkFailedAsync(claimed[1], "Status code 403", retryable: false);
        await ctx.NotificationSendRecipients.Where(r => r.Id == claimed[1].RecipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.UnconfirmedClientReference, sendId.ToString())
                .SetProperty(r => r.FirstFailedAtUtc, DateTime.UtcNow.AddHours(-80)));
        return (sendId, claimed[1].RecipientId);
    }

    [Fact]
    public async Task RetryFailed_PutsFailedRowsBackInTheQueue_KeepingTheirReference()
    {
        await using var ctx = fixture.CreateContext();
        var (sendId, failedId) = await SeedSendWithAFailedRowAsync(ctx);

        var outcome = await Sut(ctx).RetryFailedAsync(sendId, "admin");

        Assert.Equal(new SendRetryOutcome(SendRetryResult.Retried, 1), outcome);
        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == failedId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.NextAttemptAtUtc);
        Assert.Null(row.FirstFailedAtUtc);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
        Assert.Equal(1, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
        var claimed = Assert.Single(await ClaimAsync(Sut(verify), 10));
        Assert.Equal(failedId, claimed.RecipientId);
    }

    // A send whose rows all failed is finished with by the delivery reconciler. A retry must make
    // it due again, or the retried emails' bounces are never recorded.
    [Fact]
    public async Task RetryFailed_MakesTheSendDueForDeliveryStatusChecksAgain()
    {
        await using var ctx = fixture.CreateContext();
        var (sendId, _) = await SeedSendWithAFailedRowAsync(ctx);
        await ctx.NotificationSends.Where(s => s.Id == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.DeliveryReconciledAtUtc, DateTime.UtcNow.AddDays(-1))
                .SetProperty(s => s.DeliveryNextCheckAtUtc, DateTime.UtcNow.AddDays(1)));

        await Sut(ctx).RetryFailedAsync(sendId, "admin");

        await using var verify = Fresh();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Null(send.DeliveryReconciledAtUtc);
        Assert.Null(send.DeliveryNextCheckAtUtc);
    }

    [Fact]
    public async Task RetryFailed_WritesAnAuditEntry_WithTheCountAndNoAddress()
    {
        await using var ctx = fixture.CreateContext();
        var (sendId, _) = await SeedSendWithAFailedRowAsync(ctx);

        await Sut(ctx).RetryFailedAsync(sendId, "admin");

        await using var verify = Fresh();
        var audit = await verify.AuditEntries
            .SingleAsync(a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString() && a.Action == "RetryFailed");
        Assert.Equal("admin", audit.UserId);
        Assert.Contains("\"retried\":1", audit.NewValues);
        Assert.DoesNotContain("@", audit.NewValues);
    }

    [Fact]
    public async Task RetryFailed_OnAStoppedSend_ChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var (sendId, failedId) = await SeedSendWithAFailedRowAsync(ctx);
        await ctx.NotificationSends.Where(s => s.Id == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow));

        var outcome = await Sut(ctx).RetryFailedAsync(sendId, "admin");

        Assert.Equal(new SendRetryOutcome(SendRetryResult.Stopped, 0), outcome);
        await using var verify = Fresh();
        Assert.Equal("Failed", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == failedId)).Status);
        Assert.False(await verify.AuditEntries.AnyAsync(a => a.EntityId == sendId.ToString() && a.Action == "RetryFailed"));
    }

    [Fact]
    public async Task RetryFailed_WithNoFailedRows_ReportsNothingToRetry_AndWritesNothing()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sendId = (await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
        var claimed = Assert.Single(await ClaimAsync(sut, 10));
        await sut.MarkSentAsync(claimed, "notify-1", mocked: false);

        var outcome = await sut.RetryFailedAsync(sendId, "admin");

        Assert.Equal(new SendRetryOutcome(SendRetryResult.NothingToRetry, 0), outcome);
        await using var verify = Fresh();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
        Assert.False(await verify.AuditEntries.AnyAsync(a => a.EntityId == sendId.ToString() && a.Action == "RetryFailed"));
    }

    // An erased subscriber's row has no address to send to, so it is not put back.
    [Fact]
    public async Task RetryFailed_LeavesAFailedRowWithNoSubscriberAlone()
    {
        await using var ctx = fixture.CreateContext();
        var (sendId, failedId) = await SeedSendWithAFailedRowAsync(ctx);
        await ctx.NotificationSendRecipients.Where(r => r.Id == failedId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SubscriberId, (Guid?)null));

        var outcome = await Sut(ctx).RetryFailedAsync(sendId, "admin");

        Assert.Equal(SendRetryResult.NothingToRetry, outcome.Result);
    }

    [Fact]
    public async Task RetryFailed_UnknownSend_ReportsNotFound()
    {
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RetryFailedAsync(Guid.NewGuid(), "admin");

        Assert.Equal(new SendRetryOutcome(SendRetryResult.NotFound, 0), outcome);
    }

    // ── Enqueue ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_NeverClaimsARowWithNoSubscriber()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = null,
            Status = "Pending", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var claimed = await ClaimAsync(Sut(ctx), 10);

        Assert.Empty(claimed);
    }

    [Fact]
    public async Task Enqueue_WritesOneRecipientRowPerFollower()
    {
        await FollowerAsync();
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.NotNull(sendId);
        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(2, send.RecipientCount);
        Assert.Equal(2, await ctx.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId));
    }

    [Fact]
    public async Task Enqueue_WritesTheRuleKey()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", "page-change");

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal("page-change", send.RuleKey);
    }

    [Fact]
    public async Task Enqueue_WritesOneQueueAuditEntry_WithTheSendHeader()
    {
        var templateVersionId = Guid.NewGuid();
        await FollowerAsync();
        var duplicateEmail = $"dup-{Guid.NewGuid():N}@school.test";
        await FollowerAsync(email: duplicateEmail);
        await FollowerAsync(email: duplicateEmail);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", templateVersionId, "editor", "page-change");

        var audit = await ctx.AuditEntries.SingleAsync(
            a => a.EntityType == "NotificationSend" && a.Action == "Queue" && a.EntityId == sendId.ToString());
        Assert.Equal("editor", audit.UserId);
        Assert.Contains("\"recipientCount\":2", audit.NewValues);
        Assert.Contains("\"duplicatesSkipped\":1", audit.NewValues);
        Assert.Contains("\"subject\":\"Page updated\"", audit.NewValues);
        Assert.Contains($"\"emailTemplateVersionId\":\"{templateVersionId}\"", audit.NewValues);
        Assert.Contains("\"ruleKey\":\"page-change\"", audit.NewValues);
    }

    [Fact]
    public async Task Enqueue_WritesNoAuditRowPerRecipient()
    {
        await FollowerAsync();
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.False(await ctx.AuditEntries.AnyAsync(a => a.EntityType == "NotificationSendRecipient"));
        Assert.Equal(1, await ctx.AuditEntries.CountAsync(a => a.EntityId == sendId.ToString()));
    }

    [Fact]
    public async Task TheQueueAudit_CarriesNoAddressOrSubscriberId()
    {
        var followerId = await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var audit = await ctx.AuditEntries.SingleAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString());
        Assert.DoesNotContain(followerId.ToString(), audit.NewValues);
        Assert.DoesNotContain("@school.test", audit.NewValues);
    }

    [Fact]
    public async Task AConfirmedOversizedSend_IsRecordedInTheQueueAudit()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null, recipientCeilingConfirmed: true);

        var audit = await ctx.AuditEntries.SingleAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString());
        Assert.Contains("\"recipientCeilingConfirmed\":true", audit.NewValues);
    }

    [Fact]
    public async Task Enqueue_WithNoFollowers_WritesNothing()
    {
        // An empty send in the history would say an email went out when none did.
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null));
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task Enqueue_ExcludesSuppressedAndUnconfirmedSubscribers()
    {
        // Excluded here rather than at send time so the count recorded on the send is the number of
        // people who will actually be emailed — the same figure the editor was shown.
        await FollowerAsync();
        await FollowerAsync(suppressed: true);
        await FollowerAsync(confirmed: false);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(1, send.RecipientCount);
    }

    [Fact]
    public async Task Enqueue_ExcludesAFollowerSharingAnAddressWithASuppressedRow()
    {
        // The address is the unit of suppression: a bounce recorded against one row must stop a
        // second row for the same address being mailed too, even though that row was never itself
        // marked suppressed.
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        var suppressedId = Guid.NewGuid();
        _subscriberIds.Add(suppressedId);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = suppressedId, UserSub = null, EmailNormalised = sharedEmail, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
            });
            await seed.SaveChangesAsync();
        }
        var sharingFollower = await FollowerAsync(email: sharedEmail);
        var otherFollower = await FollowerAsync();
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(1, send.RecipientCount);
        Assert.False(await ctx.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && r.SubscriberId == sharingFollower));
        Assert.True(await ctx.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && r.SubscriberId == otherFollower));
    }

    [Fact]
    public async Task Enqueue_TwoAccountsOnOneAddress_EmailsItOnce_AndRecordsTheOther()
    {
        // Two DfE Sign-in accounts can share a mailbox — the partial unique indexes allow it
        // deliberately. The earlier-created row is kept, and the later one is recorded rather than
        // silently dropped. The anonymous case is the next test.
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        var earlier = await FollowerAsync(email: sharedEmail);
        var later = await FollowerAsync(email: sharedEmail);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(1, send.RecipientCount);
        var kept = await ctx.NotificationSendRecipients.SingleAsync(
            r => r.NotificationSendId == sendId && r.Status == "Pending");
        Assert.Equal(earlier, kept.SubscriberId);
        var duplicate = await ctx.NotificationSendRecipients.SingleAsync(
            r => r.NotificationSendId == sendId && r.SubscriberId == later);
        Assert.Equal("Skipped", duplicate.Status);
        Assert.Equal("DuplicateAddress", duplicate.SkipReason);
    }

    [Fact]
    public async Task Enqueue_AConfirmedFollowerWhoIsNotSignedIn_IsEmailed()
    {
        var anonymous = await FollowerAsync(signedIn: false);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var row = await ctx.NotificationSendRecipients.SingleAsync(
            r => r.NotificationSendId == sendId && r.SubscriberId == anonymous);
        Assert.Equal("Pending", row.Status);
    }

    [Fact]
    public async Task Enqueue_AnAccountAndAnAnonymousFollowerOnOneAddress_EmailsItOnce()
    {
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        await FollowerAsync(email: sharedEmail);
        await FollowerAsync(email: sharedEmail, signedIn: false);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(1, send.RecipientCount);
        Assert.Equal(1, await ctx.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    [Fact]
    public void OrderForInsert_MergesKeptAndDuplicateRows_InAscendingIdOrder()
    {
        // Rows are ordered by subscriber id across both groups, kept and duplicate alike. This only
        // fixes the order rows are added to the change tracker; the lock order itself is taken
        // explicitly by the enqueue (see the pg_locks test below), because EF does not promise to
        // emit inserts in the order they were added. The lower id is put in "duplicates" and the
        // higher one in "keep", so grouping keep-then-duplicate fails this.
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.OrderBy(id => id).ToArray();
        var (lower, higher) = (ids[0], ids[1]);

        var keep = new List<AudienceMember> { new(higher, "higher@school.test", true, DateTime.UtcNow) };
        var duplicates = new List<AudienceMember> { new(lower, "lower@school.test", true, DateTime.UtcNow) };

        var ordered = NotificationOutbox.OrderForInsert(keep, duplicates);

        Assert.Equal([lower, higher], ordered.Select(x => x.Member.SubscriberId));
        Assert.Equal("Skipped", ordered[0].Status);
        Assert.Equal("DuplicateAddress", ordered[0].SkipReason);
        Assert.Equal("Pending", ordered[1].Status);
        Assert.Null(ordered[1].SkipReason);
    }

    [Fact]
    public async Task Enqueue_LocksSubscriberRowsInIdOrder_SoABlockedLowestRowLeavesEveryHigherRowFree()
    {
        // The enqueue locks every recipient's subscriber row in ascending id order before it writes
        // anything, so the lock order does not depend on the order EF emits the inserts in. Forced
        // directly: a raw connection holds the lowest subscriber row, the enqueue is left blocked on
        // it, and a third connection then checks with NOWAIT that every higher row is still free. A
        // path that takes any higher row first (by FK check or otherwise) would already hold it,
        // and the NOWAIT select would throw. The audience is well past the size at which a sort is
        // stable, and the shared-address duplicates are interleaved with the kept rows, so the
        // insert commands have every chance to come out of order.
        var ids = new List<Guid>();
        for (var i = 0; i < 24; i++)
        {
            ids.Add(await FollowerAsync());
            var shared = $"shared-{Guid.NewGuid():N}@school.test";
            ids.Add(await FollowerAsync(email: shared));
            ids.Add(await FollowerAsync(email: shared));
        }
        var ordered = ids.OrderBy(id => id).ToArray();
        var lowest = ordered[0];
        var higher = ordered[1..];

        await using var holdConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holdConnection.OpenAsync();
        await using var holdTx = await holdConnection.BeginTransactionAsync();
        await using (var holdCommand = new Npgsql.NpgsqlCommand(
            "SELECT id FROM subscribers WHERE id = @id FOR UPDATE", holdConnection, holdTx))
        {
            holdCommand.Parameters.AddWithValue("id", lowest);
            await using var reader = await holdCommand.ExecuteReaderAsync();
        }
        await using var pidCommand = new Npgsql.NpgsqlCommand("SELECT pg_backend_pid()", holdConnection, holdTx);
        var holderPid = (int)(await pidCommand.ExecuteScalarAsync())!;

        await using var ctx = fixture.CreateContext();
        var enqueue = Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        try
        {
            var enqueuePid = await WaitUntilBlockedByAsync(holderPid);

            // Every subscriber lock is taken before any recipient row is written, so the order EF
            // writes them in cannot decide the lock order. While blocked, the enqueue holds no
            // lock on the recipients table at all.
            await using (var locksConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString))
            {
                await locksConnection.OpenAsync();
                await using var locksCommand = new Npgsql.NpgsqlCommand(
                    "SELECT count(*) FROM pg_locks l JOIN pg_class c ON c.oid = l.relation " +
                    "WHERE l.pid = @pid AND c.relname = 'notification_send_recipients'", locksConnection);
                locksCommand.Parameters.AddWithValue("pid", enqueuePid);
                Assert.Equal(0L, (long)(await locksCommand.ExecuteScalarAsync())!);
            }

            await using var probeConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await probeConnection.OpenAsync();
            await using var probeTx = await probeConnection.BeginTransactionAsync();
            await using var probeCommand = new Npgsql.NpgsqlCommand(
                "SELECT id FROM subscribers WHERE id = ANY(@ids) FOR UPDATE NOWAIT", probeConnection, probeTx);
            probeCommand.Parameters.AddWithValue("ids", higher);
            var probed = new List<Guid>();
            await using (var probeReader = await probeCommand.ExecuteReaderAsync())
            {
                while (await probeReader.ReadAsync()) probed.Add(probeReader.GetGuid(0));
            }
            Assert.Equal(higher.Length, probed.Count);
            await probeTx.RollbackAsync();
        }
        finally
        {
            await holdTx.CommitAsync();
        }

        var sendId = await enqueue;
        Assert.NotNull(sendId);
        await using var verify = Fresh();
        Assert.Equal(ids.Count, await verify.NotificationSendRecipients.CountAsync(r => r.NotificationSendId == sendId));
    }

    // Polls until some other backend is waiting on a lock the given backend holds, and returns
    // that backend's pid. Matches on pg_blocking_pids rather than query text, because a wait
    // inside an FK check reports the statement that triggered it, not the lock it is waiting for.
    // Bounded so a regression fails the test instead of hanging it.
    private async Task<int> WaitUntilBlockedByAsync(int holderPid)
    {
        for (var i = 0; i < 200; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT pid FROM pg_stat_activity WHERE @holder = ANY(pg_blocking_pids(pid)) LIMIT 1",
                pollConnection);
            poll.Parameters.AddWithValue("holder", holderPid);
            if (await poll.ExecuteScalarAsync() is int blockedPid) return blockedPid;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"Timed out waiting for a backend blocked by pid {holderPid}");
        return 0;
    }

    [Fact]
    public async Task AOnlyDuplicateAudience_StillWritesTheSend()
    {
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        await FollowerAsync(email: sharedEmail);
        await FollowerAsync(email: sharedEmail);
        await using var ctx = fixture.CreateContext();

        var sendId = await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.NotNull(sendId);
        Assert.Equal(1, await ctx.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    // ── Claiming ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_TakesPendingRows_AndMarksThemSending()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var claimed = await ClaimAsync(sut, 10);

        var only = Assert.Single(claimed);
        Assert.EndsWith("@school.test", only.Email);
        Assert.Equal(1, only.Attempts);
        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == only.RecipientId);
        Assert.Equal("Sending", row.Status);
    }

    [Fact]
    public async Task ASecondClaim_DoesNotSeeRowsTheFirstAlreadyTook()
    {
        // The property the whole claim design exists for: both production replicas run this loop.
        await FollowerAsync();
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var first = await ClaimAsync(sut, 10);
        var second = await ClaimAsync(sut, 10);

        Assert.Equal(2, first.Count);
        Assert.Empty(second);
    }

    [Fact]
    public async Task Claim_RespectsTheBatchSize()
    {
        await FollowerAsync();
        await FollowerAsync();
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.Equal(2, (await ClaimAsync(sut, 2)).Count);
    }

    [Fact]
    public async Task Claim_ReportsWhetherTheSubscriberIsNowSuppressed()
    {
        // A bounce recorded against an earlier send can land between the moment a row is written
        // and the moment it is claimed. The claim has to see that, not just what enqueue saw.
        var suppressedId = await FollowerAsync();
        var mailableId = await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        await ctx.Subscribers.Where(s => s.Id == suppressedId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow)
                .SetProperty(s => s.SuppressionReason, "permanent-failure"));

        var claimed = await ClaimAsync(sut, 10);

        Assert.True(claimed.Single(r => r.SubscriberId == suppressedId).Suppressed);
        Assert.False(claimed.Single(r => r.SubscriberId == mailableId).Suppressed);
    }

    // The claim and the recheck just before the send read the same three facts. Each row below
    // makes one of them true. The recheck must give the same answer as the claim for every row.
    [Fact]
    public async Task ClaimAndRecheck_GiveTheSameSuppressedFollowingAndAddressAnswers()
    {
        var mailableId = await FollowerAsync();
        var suppressedId = await FollowerAsync();
        var leaverId = await FollowerAsync();
        var movedId = await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        // The summary row was gathered for the earlier address, so a move makes it AddressChanged.
        var digestSendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = digestSendId, Kind = NotificationSendKinds.DailyDigest, PageNodeId = _pageId,
            Subject = "Summary", CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = digestSendId, SubscriberId = movedId, Status = "Pending",
            CreatedAtUtc = DateTime.UtcNow, SentToEmail = $"{movedId:N}@school.test"
        });
        await ctx.SaveChangesAsync();

        await ctx.Subscribers.Where(s => s.Id == suppressedId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        await ctx.PageSubscriptions.Where(p => p.SubscriberId == leaverId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == movedId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, $"moved-{movedId:N}@school.test"));

        var mine = new[] { mailableId, suppressedId, leaverId, movedId };
        var claimed = (await ClaimAsync(sut, 50)).Where(r => mine.Contains(r.SubscriberId)).ToList();
        Assert.Equal(5, claimed.Count);

        foreach (var row in claimed)
        {
            var rechecked = await sut.RecheckAsync(row);
            Assert.NotNull(rechecked);
            Assert.Equal(row.Suppressed, rechecked.Suppressed);
            Assert.Equal(row.StillFollowing, rechecked.StillFollowing);
            Assert.Equal(row.AddressChanged, rechecked.AddressChanged);
        }

        var digest = claimed.Single(r => r.SendId == digestSendId);
        Assert.True(digest.AddressChanged);
        var pageRows = claimed.Where(r => r.SendId != digestSendId).ToDictionary(r => r.SubscriberId);
        Assert.True(pageRows[suppressedId].Suppressed);
        Assert.False(pageRows[leaverId].StillFollowing);
        Assert.False(pageRows[movedId].AddressChanged);
        Assert.False(pageRows[mailableId].Suppressed || pageRows[mailableId].AddressChanged);
        Assert.True(pageRows[mailableId].StillFollowing);
    }

    [Fact]
    public async Task Claim_ReportsSuppressedWhenADifferentRowSharesTheSuppressedAddress()
    {
        // Suppression lands on whichever row the reconciler resolved a bounce against, which need
        // not be the row a pending recipient was written for. The claim has to see the address, not
        // just this row's own flag.
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        var followerId = await FollowerAsync(email: sharedEmail);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var otherRowId = Guid.NewGuid();
        _subscriberIds.Add(otherRowId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = otherRowId, UserSub = null, EmailNormalised = sharedEmail, Origin = "Anonymous",
            CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();

        var claimed = await ClaimAsync(sut, 10);

        Assert.True(claimed.Single(r => r.SubscriberId == followerId).Suppressed);
    }

    [Fact]
    public async Task Claim_SkipsACancelledSend()
    {
        // A cancel has to stop the remainder even if a drain is already running.
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        await sut.CancelAsync(sendId!.Value, "admin");

        Assert.Empty(await ClaimAsync(sut, 10));
    }

    // ── Resuming rows a dead worker left behind ────────────────────────────

    // A batch can outlive its lease. Another worker then reclaims the row, and the first worker's
    // late result must change nothing.
    private async Task<(ClaimedRecipient Stale, ClaimedRecipient Fresh, NotificationOutbox Sut)> ReclaimedAfterTheLeaseAsync()
    {
        await FollowerAsync();
        var clock = new SteppableTimeProvider(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero));
        var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var stale = Assert.Single(await ClaimAsync(sut, 10));
        await AgeClaimsAsync(NotificationOutbox.SendingLease + TimeSpan.FromSeconds(1));
        var fresh = Assert.Single(await ClaimAsync(sut, 10));
        Assert.Equal(stale.RecipientId, fresh.RecipientId);
        return (stale, fresh, sut);
    }

    [Fact]
    public async Task MarkSent_AfterAnotherWorkerReclaimedTheRow_ChangesNothing()
    {
        var (stale, fresh, sut) = await ReclaimedAfterTheLeaseAsync();

        Assert.False(await sut.MarkSentAsync(stale, "late", mocked: false));

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == stale.RecipientId);
        Assert.Equal("Sending", row.Status);
        Assert.Equal(fresh.Attempts, row.Attempts);
        Assert.Null(row.NotifyMessageId);
    }

    [Fact]
    public async Task ALateRetryableFailure_CannotPutASentRowBackToPending()
    {
        var (stale, fresh, sut) = await ReclaimedAfterTheLeaseAsync();
        Assert.True(await sut.MarkSentAsync(fresh, "notify-2", mocked: false));

        Assert.False(await sut.MarkFailedAsync(stale, "timeout", retryable: true));

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == stale.RecipientId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-2", row.NotifyMessageId);
    }

    [Fact]
    public async Task ALateFailureOrSkip_CannotOverwriteASentRow()
    {
        var (stale, fresh, sut) = await ReclaimedAfterTheLeaseAsync();
        Assert.True(await sut.MarkSentAsync(fresh, "notify-2", mocked: false));

        Assert.False(await sut.MarkFailedAsync(stale, "bad", retryable: false));
        Assert.False(await sut.MarkSkippedAsync(stale, "SendCancelled"));

        await using var verify = Fresh();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == stale.RecipientId)).Status);
    }

    [Fact]
    public async Task TheCurrentClaim_CanStillMarkItsRow()
    {
        var (_, fresh, sut) = await ReclaimedAfterTheLeaseAsync();

        Assert.True(await sut.MarkSkippedAsync(fresh, "Suppressed"));
    }

    [Fact]
    public async Task Claim_StampsWhenTheRowWasTaken()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        var claimed = await ClaimAsync(sut, 10);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        AssertDatabaseTime(row.ClaimedAtUtc);
    }

    [Fact]
    public async Task Claim_TakesARowWhoseWorkerStoppedPartWay()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = (await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync());
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, now.UtcDateTime.AddMinutes(-11)));

        var claimed = await ClaimAsync(sut, 10);

        var only = Assert.Single(claimed);
        Assert.Equal(recipientId, only.RecipientId);
        Assert.Equal(2, only.Attempts);
        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        AssertDatabaseTime(row.ClaimedAtUtc);
    }

    [Fact]
    public async Task Claim_LeavesARowALiveWorkerIsStillSending()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-2)));

        Assert.Empty(await ClaimAsync(sut, 10));
    }

    [Fact]
    public async Task Claim_ASendingRowWithNoTimestamp_IsStampedRatherThanReclaimedAtOnce()
    {
        // A row can reach Sending with no claimed_at_utc — for example a worker that predates the
        // claim timestamp claiming it and possibly still holding it. Reclaiming it immediately would
        // hand the same email to a second worker while the first is still sending it. The settle
        // sweep stamps the row instead, so it gets one full lease before anything can take it back.
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1));

        // Not reclaimed while its timestamp is still missing.
        Assert.Empty(await ClaimAsync(sut, 10));

        await sut.SettleAsync();

        await using var afterSettle = Fresh();
        var stamped = await afterSettle.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.Equal("Sending", stamped.Status);
        AssertDatabaseTime(stamped.ClaimedAtUtc);

        // Still not reclaimed immediately after the stamp — it owns a fresh lease from here.
        Assert.Empty(await ClaimAsync(sut, 10));

        await AgeClaimsAsync(NotificationOutbox.SendingLease + TimeSpan.FromSeconds(1));
        var claimed = await ClaimAsync(sut, 10);

        var only = Assert.Single(claimed);
        Assert.Equal(recipientId, only.RecipientId);
        Assert.Equal(2, only.Attempts);
    }

    // The drain asks GOV.UK Notify for such a row before it fails it, so the settle leaves it to
    // the claim rather than failing it unasked.
    [Fact]
    public async Task ARowThatHasStoppedTheWorkerTooManyTimes_IsClaimedAtTheCeiling_NotFailedBySettle()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 5)
                .SetProperty(r => r.ClaimedAtUtc, now.UtcDateTime.AddMinutes(-11)));

        await sut.SettleAsync();
        await using (var verify = Fresh())
        {
            Assert.Equal("Sending", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId)).Status);
        }

        var only = Assert.Single(await ClaimAsync(sut, 10));
        Assert.True(only.AtCeiling);
        Assert.True(only.Reclaimed);
        // The dead worker's claim time is when that attempt may have gone.
        Assert.Equal(now.UtcDateTime.AddMinutes(-11), only.FirstFailedAtUtc);
    }

    [Fact]
    public async Task AClaimInsideTheAttemptCeiling_IsNotAtTheCeiling()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Attempts, 4));

        var only = Assert.Single(await ClaimAsync(sut, 10));

        Assert.Equal(5, only.Attempts);
        Assert.False(only.AtCeiling);
        Assert.False(only.Reclaimed);
        Assert.Null(only.FirstFailedAtUtc);
    }

    // The dead worker may have handed the email to Notify. Settling does not record the row as
    // not sent: the claim takes it back, so the drain asks Notify first.
    [Fact]
    public async Task ARowAbandonedOnAStoppedSend_IsTakenBackForTheLookup_NotSettledAsNotSent()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
        await ctx.NotificationSends.Where(s => s.Id == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, now.UtcDateTime));

        await sut.SettleAsync();
        await using (var verify = Fresh())
        {
            Assert.Equal("Sending", (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId)).Status);
        }

        var claimed = Assert.Single(await ClaimAsync(sut, 10));
        Assert.Equal(recipientId, claimed.RecipientId);
        Assert.True(claimed.Reclaimed);
    }

    // An earlier attempt got no clear answer, so the row holds a reference. A stop does not record
    // it as not sent: it may have gone. It is counted as in flight, and the claim still offers it
    // so that the drain can ask Notify.
    [Fact]
    public async Task Stop_LeavesARowThatMayHaveGoneForTheLookup()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var maybeSent = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).FirstAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == maybeSent)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UnconfirmedClientReference, sendId.ToString()));

        var outcome = await sut.CancelAsync(sendId, "admin");

        Assert.Equal(1, outcome.Stopped);
        Assert.Equal(1, outcome.InFlight);
        await sut.SettleAsync();
        var claimed = Assert.Single(await ClaimAsync(sut, 10));
        Assert.Equal(maybeSent, claimed.RecipientId);
        Assert.Equal(sendId.ToString(), claimed.UnconfirmedClientReference);
    }

    [Fact]
    public async Task Claim_ReportsSuppressionForAResumedRow()
    {
        var followerId = await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, now.UtcDateTime.AddMinutes(-11)));
        await ctx.Subscribers.Where(s => s.Id == followerId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.SuppressedAtUtc, now.UtcDateTime)
                .SetProperty(s => s.SuppressionReason, "permanent-failure"));

        var claimed = await ClaimAsync(sut, 10);

        Assert.True(Assert.Single(claimed).Suppressed);
    }

    [Fact]
    public async Task Claim_NeverTakesASentRowAgain()
    {
        await FollowerAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var recipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).Select(r => r.Id).SingleAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == recipientId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sent")
                .SetProperty(r => r.ClaimedAtUtc, now.UtcDateTime.AddDays(-1)));

        Assert.Empty(await ClaimAsync(sut, 10));
    }

    // ── The send-rate budget ────────────────────────────────────────────────

    [Fact]
    public async Task Claim_NeverExceedsTheRateInAnySixtySecondWindow()
    {
        // 1,500 rows against a 600/min limit and a 50-row batch size: the budget genuinely has to
        // bind, not just sit unused, for this test to be evidence of anything. With fewer rows than
        // the limit the claim would clear the whole seed on its first call and the assertions below
        // would hold with no throttle at all.
        const int totalRows = 1500;
        const int limit = 600;
        const int batchSize = 50;
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);

        await using (var seed = fixture.CreateContext())
        {
            for (var i = 0; i < totalRows; i++)
            {
                var id = Guid.NewGuid();
                _subscriberIds.Add(id);
                seed.Subscribers.Add(new Subscriber
                {
                    Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"{id:N}@school.test",
                    Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
                });
                seed.PageSubscriptions.Add(new PageSubscription
                {
                    Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
                });
            }
            await seed.SaveChangesAsync();
        }

        await using (var ctx = fixture.CreateContext())
        {
            var sendId = await Sut(ctx, clock).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            Assert.NotNull(sendId);
        }

        // The window uses the database clock. Each pass ages every stamp by one second, so the
        // time a claim sees is the real time plus the ageing so far.
        await ClearTheRateWindowAsync();
        var claimTimes = new List<DateTime>();
        var totalClaimed = 0;
        var emptyPassesWhileRowsRemained = 0;
        var aged = TimeSpan.Zero;
        for (var second = 0; second < 240 && totalClaimed < totalRows; second++)
        {
            await using var ctx = fixture.CreateContext();
            var sut = Sut(ctx, clock);
            var claimedAt = DateTime.UtcNow + aged;
            var claim = await sut.ClaimAsync(batchSize, limit);
            if (claim.Recipients.Count == 0) emptyPassesWhileRowsRemained++;
            foreach (var _ in claim.Recipients) claimTimes.Add(claimedAt);
            foreach (var r in claim.Recipients) await sut.MarkSentAsync(r, "notify-x", mocked: false);
            totalClaimed += claim.Recipients.Count;
            await AgeClaimsAsync(TimeSpan.FromSeconds(1));
            aged += TimeSpan.FromSeconds(1);
        }

        // No starvation: every row was eventually claimed rather than stuck behind the budget
        // forever, which is the failure mode a sliding window that never recovers would produce.
        Assert.Equal(totalRows, totalClaimed);
        // The budget actually engaged: every successful claim takes a full batch until the very
        // last one (the budget either has room for batchSize or none at all here), so counting
        // non-empty passes proves nothing — it is always totalRows / batchSize regardless of any
        // throttle. What only a real throttle produces is at least one pass that came back empty
        // while rows were still waiting to be claimed; with no throttle at all every pass would
        // claim a full batch and this count would be zero.
        Assert.True(
            emptyPassesWhileRowsRemained > 0,
            "no pass ever came back empty while rows remained — the budget may not have engaged");
        foreach (var t in claimTimes)
        {
            var windowCount = claimTimes.Count(c => c > t.AddSeconds(-60) && c <= t);
            Assert.True(windowCount <= limit, $"{windowCount} claimed in the 60s ending {t:O}");
        }
    }

    [Fact]
    public async Task Claim_RecoversBudgetAsTheWindowSlides()
    {
        const int limit = 10;
        for (var i = 0; i < 20; i++) await FollowerAsync();
        await ClearTheRateWindowAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx, clock).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        }

        async Task<int> ClaimCountAsync()
        {
            await using var ctx = fixture.CreateContext();
            return (await Sut(ctx, clock).ClaimAsync(10, limit)).Recipients.Count;
        }

        // The whole budget, taken at t, and handed to Notify.
        Assert.Equal(10, await ClaimCountAsync());
        await MarkThisClassesClaimsSentAsync();

        // Still inside the same 60s window as the first claim: nothing left to give.
        await AgeClaimsAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, await ClaimCountAsync());

        // Past 60s since the first claim: the window has slid clear of it, and the budget is whole
        // again.
        await AgeClaimsAsync(TimeSpan.FromSeconds(31));
        Assert.Equal(10, await ClaimCountAsync());
    }

    private async Task MarkThisClassesClaimsSentAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends.Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId) && r.Status == "Sending")
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Sent"));
    }

    // A long batch: its rows were claimed more than a minute ago and are still being sent. They
    // can still go to Notify in this minute, so they still use the budget.
    [Fact]
    public async Task Claim_CountsRowsStillBeingSentAfterTheirMinute()
    {
        const int limit = 10;
        for (var i = 0; i < 20; i++) await FollowerAsync();
        await ClearTheRateWindowAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        }

        await using var first = fixture.CreateContext();
        Assert.Equal(10, (await Sut(first).ClaimAsync(10, limit)).Recipients.Count);
        await AgeClaimsAsync(TimeSpan.FromSeconds(61));

        await using var second = fixture.CreateContext();
        var claim = await Sut(second).ClaimAsync(10, limit);
        Assert.Empty(claim.Recipients);
        Assert.True(claim.BudgetExhausted);
    }

    // A limit below the batch size does not make an empty outbox look throttled, so the worker
    // does not poll it at the throttled rate.
    [Fact]
    public async Task Claim_WithALimitBelowTheBatchSize_OnAnEmptyOutbox_IsNotThrottled()
    {
        await ClearTheRateWindowAsync();
        await using var ctx = fixture.CreateContext();

        var claim = await Sut(ctx).ClaimAsync(50, 10);

        Assert.Empty(claim.Recipients);
        Assert.False(claim.BudgetExhausted);
    }

    [Fact]
    public async Task TwoWorkersShareOneBudget()
    {
        const int limit = 60;
        for (var i = 0; i < 200; i++) await FollowerAsync();
        await ClearTheRateWindowAsync();
        var now = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new SteppableTimeProvider(now);
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx, clock).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        }

        async Task<int> ClaimBatchAsync()
        {
            await using var ctx = fixture.CreateContext();
            var claim = await Sut(ctx, clock).ClaimAsync(50, limit);
            return claim.Recipients.Count;
        }

        var firstRound = await Task.WhenAll(ClaimBatchAsync(), ClaimBatchAsync());
        var secondRound = await Task.WhenAll(ClaimBatchAsync(), ClaimBatchAsync());

        Assert.Equal(limit, firstRound.Sum());
        Assert.Equal(0, secondRound.Sum());

        await using var verify = fixture.CreateContext();
        var probe = await Sut(verify, clock).ClaimAsync(1, limit);
        Assert.True(probe.BudgetExhausted);
    }

    // ── Outcomes ────────────────────────────────────────────────────────────

    [Fact]
    public async Task MarkSent_RecordsNotifysId_AndCompletesTheSend()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = await ClaimAsync(sut, 10);

        await sut.MarkSentAsync(claimed[0], "notify-message-1", mocked: false);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-message-1", row.NotifyMessageId);
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.NotNull(send.CompletedAtUtc);
    }

    [Fact]
    public async Task MarkSent_RecordsMocked()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = await ClaimAsync(sut, 10);

        await sut.MarkSentAsync(claimed[0], "notify-message-1", mocked: true);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.True(row.Mocked);
    }

    [Fact]
    public async Task ARetryableFailure_GoesBackToPendingWithABackOff()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = await ClaimAsync(sut, 10);

        await sut.MarkFailedAsync(claimed[0], "timeout", retryable: true);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.Equal("Pending", row.Status);
        Assert.NotNull(row.NextAttemptAtUtc);
        Assert.True(row.NextAttemptAtUtc > DateTime.UtcNow);
        // Backed off, so an immediate re-drain does not pick it straight back up.
        Assert.Empty(await ClaimAsync(sut, 10));
    }

    [Fact]
    public async Task ANonRetryableFailure_IsParkedRatherThanRetried()
    {
        // A 400 from Notify will fail identically however many times it is retried. Parking it is
        // what stops the job spinning on a malformed personalisation until somebody notices.
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = await ClaimAsync(sut, 10);

        await sut.MarkFailedAsync(claimed[0], "Missing personalisation", retryable: false);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
        Assert.Empty(await ClaimAsync(sut, 10));
    }

    // Unexpected failures spend attempts. The claim after the last one reports the ceiling, and
    // the drain then asks GOV.UK Notify rather than sending again.
    [Fact]
    public async Task UnexpectedFailures_ReachTheAttemptCeiling()
    {
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        for (var i = 0; i < 5; i++)
        {
            var batch = await ClaimAsync(sut, 10);
            Assert.False(Assert.Single(batch).AtCeiling);
            await sut.MarkFailedAsync(batch[0], "unexpected", retryable: true);
            // Clear the back-off so the loop can claim again without waiting.
            await ctx.NotificationSendRecipients
                .Where(r => r.Id == batch[0].RecipientId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAtUtc, (DateTime?)null));
        }

        Assert.True(Assert.Single(await ClaimAsync(sut, 10)).AtCeiling);
    }

    [Fact]
    public async Task Cancel_StopsPendingRowsButLeavesSentOnesAlone()
    {
        // Already-sent emails cannot be recalled; the point of cancelling is the remainder.
        await FollowerAsync();
        await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = await ClaimAsync(sut, 1);
        await sut.MarkSentAsync(claimed[0], "notify-1", mocked: false);

        var outcome = await sut.CancelAsync(sendId!.Value, "admin");

        Assert.Equal(SendStopResult.Stopped, outcome.Result);
        Assert.Equal(1, outcome.Stopped);
        await using var verify = Fresh();
        Assert.Equal(1, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
        Assert.Equal(1, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.SkipReason == "SendCancelled"));
    }

    // ── Stopping a send ─────────────────────────────────────────────────────

    private async Task<Guid> SeedStoppableSendAsync(int watchers)
    {
        for (var i = 0; i < watchers; i++) await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        return (await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;
    }

    // An exception message can quote the address being sent to. The stored error is shown on an
    // admin page and kept with the send, so the address in it is masked when it is written.
    [Fact]
    public async Task MarkFailed_StoresTheErrorWithAnyAddressMasked()
    {
        await SeedStoppableSendAsync(1);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var claimed = await ClaimAsync(sut, 1);

        await sut.MarkFailedAsync(claimed[0], "Socket closed sending to pat.jones@example.test", retryable: false);

        await using var verify = Fresh();
        var failed = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.DoesNotContain("pat.jones@example.test", failed.LastError);
        Assert.StartsWith("Socket closed sending to ", failed.LastError);
    }

    [Fact]
    public async Task Stop_PartWayThroughASend_StopsWaitingRows_AndLeavesSentAndFailedRowsExactlyAsTheyWere()
    {
        var sendId = await SeedStoppableSendAsync(6);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var claimed = await ClaimAsync(sut, 3);
        await sut.MarkSentAsync(claimed[0], "notify-1", mocked: false);
        await sut.MarkFailedAsync(claimed[1], "Bad personalisation", retryable: false);
        // claimed[2] is left Sending: the row already handed to a worker.

        var outcome = await sut.CancelAsync(sendId, "admin@school.test");

        Assert.Equal(SendStopResult.Stopped, outcome.Result);
        Assert.Equal(3, outcome.Stopped);
        Assert.Equal(1, outcome.InFlight);
        Assert.Equal(1, outcome.AlreadySent);
        await using var verify = Fresh();
        var sent = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.Equal("Sent", sent.Status);
        Assert.Equal("notify-1", sent.NotifyMessageId);
        Assert.Null(sent.SkipReason);
        var failed = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[1].RecipientId);
        Assert.Equal("Failed", failed.Status);
        Assert.Equal("Bad personalisation", failed.LastError);
        var sending = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[2].RecipientId);
        Assert.Equal("Sending", sending.Status);
        Assert.Equal(3, await verify.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.Status == "Skipped" && r.SkipReason == "SendCancelled"));
    }

    [Fact]
    public async Task Stop_RecordsWhoStoppedItAndWhen()
    {
        var sendId = await SeedStoppableSendAsync(1);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).CancelAsync(sendId, "admin@school.test");

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal("admin@school.test", send.CancelledBy);
        Assert.NotNull(send.CancelledAtUtc);
        Assert.True(send.CancelledAtUtc > DateTime.UtcNow.AddHours(-1));
    }

    [Fact]
    public async Task Stop_AFinishedSend_ChangesNothing_AndIsNotAudited()
    {
        var sendId = await SeedStoppableSendAsync(1);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var claimed = await ClaimAsync(sut, 1);
        await sut.MarkSentAsync(claimed[0], "notify-1", mocked: false);
        Assert.NotNull((await ctx.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);

        var outcome = await sut.CancelAsync(sendId, "admin");

        Assert.Equal(SendStopResult.AlreadyFinished, outcome.Result);
        await using var verify = Fresh();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Null(send.CancelledAtUtc);
        Assert.False(await verify.AuditEntries.AnyAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString() && a.Action == "Stop"));
    }

    [Fact]
    public async Task Stop_WithNothingInFlight_MarksTheSendFinished()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).CancelAsync(sendId, "admin");

        var send = await ctx.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.NotNull(send.CompletedAtUtc);
    }

    [Fact]
    public async Task Stop_WithEmailsInFlight_LeavesFinishingToThoseEmails()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var claimed = await ClaimAsync(sut, 1);

        await sut.CancelAsync(sendId, "admin");

        Assert.Null((await ctx.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);

        await sut.MarkSentAsync(claimed[0], "notify-1", mocked: false);

        await using var verify = Fresh();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task ARetryableFailureAfterAStop_IsNotPutBackInTheQueue()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var claimed = await ClaimAsync(sut, 1);
        await sut.CancelAsync(sendId, "admin");

        await sut.MarkFailedAsync(claimed[0], "503", retryable: true);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed[0].RecipientId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
        Assert.Equal("503", row.LastError);
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.NotNull(send.CompletedAtUtc);
        Assert.Empty(await ClaimAsync(sut, 10));
    }

    [Fact]
    public async Task ARetryableFailureRacingAStop_NeverLeavesTheRowPendingOnAStoppedSend()
    {
        // Both transactions start from the same claimed row and run concurrently; whichever the
        // database serialises first, the row must never end up Pending on a send the claim will
        // never offer again.
        var sendId = await SeedStoppableSendAsync(1);
        ClaimedRecipient claimed;
        await using (var ctx = fixture.CreateContext())
        {
            var sut = Sut(ctx);
            claimed = (await ClaimAsync(sut, 1))[0];
        }
        var recipientId = claimed.RecipientId;

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        var failTask = Sut(ctxA).MarkFailedAsync(claimed, "503", retryable: true);
        var stopTask = Sut(ctxB).CancelAsync(sendId, "admin");
        await Task.WhenAll(failTask, stopTask);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.NotEqual("Pending", row.Status);
    }

    [Fact]
    public async Task ClaimsRacingAStop_NeverBothClaimAndSkipARow()
    {
        const int total = 200;
        var sendId = await SeedStoppableSendAsync(total);

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        await using var ctxC = fixture.CreateContext();

        var claimATask = Sut(ctxA).ClaimAsync(50, int.MaxValue);
        var claimBTask = Sut(ctxB).ClaimAsync(50, int.MaxValue);
        var stopTask = Sut(ctxC).CancelAsync(sendId, "admin");
        await Task.WhenAll(claimATask, claimBTask, stopTask);
        var claimA = await claimATask;
        var claimB = await claimBTask;

        var claimedIdsA = claimA.Recipients.Select(r => r.RecipientId).ToHashSet();
        var claimedIdsB = claimB.Recipients.Select(r => r.RecipientId).ToHashSet();
        Assert.Empty(claimedIdsA.Intersect(claimedIdsB));
        var claimedIds = claimedIdsA.Union(claimedIdsB).ToHashSet();

        await using var verify = Fresh();
        var rows = await verify.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).ToListAsync();
        Assert.Equal(total, rows.Count);
        Assert.DoesNotContain(rows, r => r.Status == "Pending");
        foreach (var row in rows)
        {
            Assert.Equal(claimedIds.Contains(row.Id), row.Status != "Skipped");
        }
        Assert.Equal(total, claimedIds.Count + rows.Count(r => r.Status == "Skipped"));
    }

    [Fact]
    public async Task Stop_IsAllOrNothing()
    {
        // The audit insert is the last write CancelAsync makes, and the only one that goes through
        // SaveChangesAsync — everything before it is ExecuteUpdate or raw SQL, which bypasses this
        // interceptor. Forcing exactly that write to fail is what proves the whole thing rolls back
        // together rather than leaving the send stamped cancelled with nothing actually stopped.
        var sendId = await SeedStoppableSendAsync(3);
        await using var throwingCtx = BuildContextWithStopAuditInterceptor();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new NotificationOutbox(throwingCtx).CancelAsync(sendId, "admin"));

        await using var verify = Fresh();
        Assert.Equal(3, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Null(send.CancelledAtUtc);
        Assert.False(await verify.AuditEntries.AnyAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString() && a.Action == "Stop"));
    }

    private DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext BuildContextWithStopAuditInterceptor()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<
                DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>()
            .UseNpgsql(fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure())
            .AddInterceptors(new ThrowingStopAuditInterceptor())
            .Options;
        return new DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext(
            options, new FakeCurrentUserService());
    }

    private sealed class ThrowingStopAuditInterceptor
        : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>>
            SavingChangesAsync(
                Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            var ctx = eventData.Context;
            if (ctx is not null)
            {
                var pendingStopAudit = ctx.ChangeTracker.Entries<AuditEntry>()
                    .Any(e => e.State == Microsoft.EntityFrameworkCore.EntityState.Added
                              && e.Entity.Action == "Stop");
                if (pendingStopAudit)
                {
                    throw new InvalidOperationException(
                        "Simulated failure at the stop's audit-write step — transaction must roll back.");
                }
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task TwoStopsAtOnce_StopTheSendOnce()
    {
        var sendId = await SeedStoppableSendAsync(4);
        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();

        var results = await Task.WhenAll(
            Sut(ctxA).CancelAsync(sendId, "admin-a"),
            Sut(ctxB).CancelAsync(sendId, "admin-b"));

        Assert.Single(results, r => r.Result == SendStopResult.Stopped);
        Assert.Single(results, r => r.Result == SendStopResult.AlreadyStopped);
        await using var verify = Fresh();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString() && a.Action == "Stop"));
        var stopped = results.Single(r => r.Result == SendStopResult.Stopped);
        Assert.Equal(4, stopped.Stopped);
    }

    [Fact]
    public async Task Stop_WritesAnAuditEntryWithCountsAndNoAddress()
    {
        var email = $"{Guid.NewGuid():N}@school.test";
        var subscriberId = await FollowerAsync(email: email);
        await using var ctx = fixture.CreateContext();
        var sendId = (await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null))!.Value;

        await Sut(ctx).CancelAsync(sendId, "admin@school.test");

        var audit = await ctx.AuditEntries.SingleAsync(
            a => a.EntityType == "NotificationSend" && a.EntityId == sendId.ToString() && a.Action == "Stop");
        Assert.Equal("admin@school.test", audit.UserId);
        Assert.Contains("\"stopped\":1", audit.NewValues);
        Assert.DoesNotContain(email, audit.NewValues);
        Assert.DoesNotContain(subscriberId.ToString(), audit.NewValues);
    }

    [Fact]
    public async Task Stop_UnknownSend_ReportsNotFound_AndWritesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var unknownSendId = Guid.NewGuid();

        var outcome = await Sut(ctx).CancelAsync(unknownSendId, "admin");

        Assert.Equal(SendStopResult.NotFound, outcome.Result);
        Assert.False(await ctx.AuditEntries.AnyAsync(
            a => a.Action == "Stop" && a.EntityId == unknownSendId.ToString()));
    }

    [Fact]
    public async Task IsSendCancelled_ReflectsTheSend()
    {
        var sendId = await SeedStoppableSendAsync(1);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        Assert.False(await sut.IsSendCancelledAsync(sendId));
        await sut.CancelAsync(sendId, "admin");
        Assert.True(await sut.IsSendCancelledAsync(sendId));
        Assert.False(await sut.IsSendCancelledAsync(Guid.NewGuid()));
    }

    // ── Settling a stopped send ─────────────────────────────────────────────

    [Fact]
    public async Task Settle_TurnsRowsLeftWaitingOnAStoppedSendIntoNotSent_AndFinishesTheSend()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.CancelAsync(sendId, "admin");
        // Reproduces the race where a row is re-queued to Pending after the stop has already run.
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Pending"));

        var settled = await sut.SettleAsync();

        Assert.True(settled >= 1);
        await using var verify = Fresh();
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && r.Status == "Pending"));
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Settle_IsSafeToRunTwiceAtOnce()
    {
        var sendId = await SeedStoppableSendAsync(3);
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).CancelAsync(sendId, "admin");
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Pending"));

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        await Task.WhenAll(Sut(ctxA).SettleAsync(), Sut(ctxB).SettleAsync());

        await using var verify = Fresh();
        Assert.False(await verify.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    // The worker stopped between the last row's outcome and the send's completion stamp. Nothing
    // else would stamp the send, so it would say "sending" for ever.
    [Fact]
    public async Task Settle_CompletesASendWhoseRowsAreAllDoneButWasNeverStamped()
    {
        var sendId = await SeedStoppableSendAsync(2);
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Sent"));

        await Sut(ctx).SettleAsync();

        await using var verify = Fresh();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Settle_LeavesSendsThatWereNotStoppedAlone()
    {
        var sendId = await SeedStoppableSendAsync(1);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SettleAsync();

        var row = await ctx.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", row.Status);
    }
    // A follower erased between the audience read and the lock must not roll the publish back: the
    // send carries the people who are still there, and the count says so.
    [Fact]
    public async Task Enqueue_AFollowerErasedBetweenTheReadAndTheLock_IsLeftOut_AndTheSendStillQueues()
    {
        var staying = await FollowerAsync();
        var leaving = await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = new NotificationOutbox(ctx)
        {
            BeforeSubscriberLock = async () =>
            {
                await using var eraseCtx = fixture.CreateContext();
                await new SubscriberErasureService(eraseCtx, TestRateLimiter.For(eraseCtx))
                    .EraseAsync(leaving, false, "admin-sub");
            }
        };

        var sendId = await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.NotNull(sendId);
        await using var verify = Fresh();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Equal(1, send.RecipientCount);
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(staying, row.SubscriberId);
    }

    // Everyone erased before the lock leaves nobody to tell, the same as an empty audience.
    [Fact]
    public async Task Enqueue_WhenEveryFollowerIsErasedBeforeTheLock_QueuesNothing()
    {
        var only = await FollowerAsync();
        await using var ctx = fixture.CreateContext();
        var sut = new NotificationOutbox(ctx)
        {
            BeforeSubscriberLock = async () =>
            {
                await using var eraseCtx = fixture.CreateContext();
                await new SubscriberErasureService(eraseCtx, TestRateLimiter.For(eraseCtx))
                    .EraseAsync(only, false, "admin-sub");
            }
        };

        Assert.Null(await sut.EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null));

        await using var verify = Fresh();
        Assert.False(await verify.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    // ── Erasure while a send is in flight ───────────────────────────────────

    // Erasure leaves a row inside its lease to the worker holding it. The worker may finish the
    // send after the erasure has cleared the email log, and the mailer then writes a new log row
    // with the erased address. Recording the outcome removes it again.
    private async Task<(ClaimedRecipient Claimed, string Email)> ClaimThenEraseAsync(bool keepBlocked = false)
    {
        var email = $"erased-{Guid.NewGuid():N}@school.test";
        var followerId = await FollowerAsync(email: email);
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = Assert.Single(await ClaimAsync(Sut(ctx), 10));

        await using var eraseCtx = fixture.CreateContext();
        await new SubscriberErasureService(eraseCtx, TestRateLimiter.For(eraseCtx))
            .EraseAsync(followerId, keepBlocked, "admin-sub");
        return (claimed, email);
    }

    private async Task WriteEmailLogRowAsync(string recipient)
    {
        await using var ctx = fixture.CreateContext();
        ctx.EmailLogEntries.Add(new EmailLogEntry
        {
            Id = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow, Source = "Module",
            TemplateKey = "PageChanged", Recipient = recipient, Subject = "Page updated", Outcome = "Sent"
        });
        await ctx.SaveChangesAsync();
    }

    private async Task DeleteEmailLogRowsAsync(params string[] recipients)
    {
        var lowered = recipients.Select(r => r.ToLowerInvariant()).ToArray();
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => lowered.Contains(e.Recipient.ToLower())).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task MarkSent_ForARecipientErasedDuringTheSend_LeavesNoEmailLogRowForTheAddress()
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        var otherEmail = $"kept-{Guid.NewGuid():N}@school.test";
        try
        {
            await WriteEmailLogRowAsync(email);
            await WriteEmailLogRowAsync(otherEmail);
            await using var ctx = fixture.CreateContext();

            Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-id", mocked: false));

            await using var verify = Fresh();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient.ToLower() == email));
            Assert.True(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == otherEmail));
            var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
            Assert.Equal("Sent", row.Status);
            Assert.Null(row.SubscriberId);
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email, otherEmail);
        }
    }

    // "Keep blocked" leaves a bare Blocked row with the address. It is a block marker, not a
    // sign-up, so the log row for the erased person still goes.
    [Fact]
    public async Task MarkSent_ForARecipientErasedAndKeptBlockedDuringTheSend_LeavesNoEmailLogRowForTheAddress()
    {
        var (claimed, email) = await ClaimThenEraseAsync(keepBlocked: true);
        try
        {
            await WriteEmailLogRowAsync(email);
            await using var ctx = fixture.CreateContext();

            Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-id", mocked: false));

            await using var verify = Fresh();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient.ToLower() == email));
            Assert.True(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email && s.Origin == "Blocked"));
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
            await using var cleanup = fixture.CreateContext();
            await cleanup.Subscribers.Where(s => s.EmailNormalised == email).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkFailed_ForARecipientErasedDuringTheSend_LeavesNoEmailLogRowForTheAddress(bool maybeSent)
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        try
        {
            await WriteEmailLogRowAsync(email);
            await using var ctx = fixture.CreateContext();

            Assert.True(maybeSent
                ? await Sut(ctx).MarkUnavailableAsync(claimed, "timeout", claimed.SendId.ToString())
                : await Sut(ctx).MarkFailedAsync(claimed, "bad request", retryable: false));

            await using var verify = Fresh();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient.ToLower() == email));
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    [Fact]
    public async Task MarkSent_ForARecipientNotErased_KeepsTheEmailLogRow()
    {
        var email = $"kept-{Guid.NewGuid():N}@school.test";
        await FollowerAsync(email: email);
        try
        {
            await using var ctx = fixture.CreateContext();
            await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            var claimed = Assert.Single(await ClaimAsync(Sut(ctx), 10));
            await WriteEmailLogRowAsync(email);

            Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-id", mocked: false));

            await using var verify = Fresh();
            Assert.True(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // The subscriber row still exists, so the log row for the address the email went to stays,
    // even when the row has moved to a new address since the claim.
    [Fact]
    public async Task MarkSent_ForARecipientNotErasedWhoseAddressChanged_KeepsTheEmailLogRow()
    {
        var email = $"moved-{Guid.NewGuid():N}@school.test";
        var subscriberId = await FollowerAsync(email: email);
        try
        {
            await using var ctx = fixture.CreateContext();
            await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            var claimed = Assert.Single(await ClaimAsync(Sut(ctx), 10));
            await ctx.Subscribers.Where(s => s.Id == subscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, $"new-{Guid.NewGuid():N}@school.test"));
            await WriteEmailLogRowAsync(email);

            Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-id", mocked: false));

            await using var verify = Fresh();
            Assert.True(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // The address signed up again after the erasure, so a log row for it now belongs to the new
    // subscriber and stays.
    [Fact]
    public async Task MarkSent_ForAnErasedRecipientWhoseAddressSignedUpAgain_KeepsTheEmailLogRow()
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        try
        {
            var returningId = Guid.NewGuid();
            _subscriberIds.Add(returningId);
            await using (var seed = fixture.CreateContext())
            {
                seed.Subscribers.Add(new Subscriber
                {
                    Id = returningId, EmailNormalised = email, Origin = "Anonymous",
                    ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
                });
                await seed.SaveChangesAsync();
            }
            await WriteEmailLogRowAsync(email);
            await using var ctx = fixture.CreateContext();

            Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-id", mocked: false));

            await using var verify = Fresh();
            Assert.True(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // A worker that dies holding a row for an erased subscriber leaves it Sending with no
    // subscriber. The claim never offers such a row again, so the settle pass ends it once its
    // lease has passed, and the send can complete.
    [Theory]
    [InlineData(11, "Skipped", "Erased")]
    [InlineData(1, "Sending", null)]
    public async Task Settle_ASendingRowWithNoSubscriber_IsSkippedAsErased_OncePastItsLease(
        int claimedMinutesAgo, string expectedStatus, string? expectedReason)
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.Id == claimed.RecipientId)
            .ExecuteUpdateAsync(set => set.SetProperty(
                r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-claimedMinutesAgo)));

        await Sut(ctx).SettleAsync();

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal(expectedStatus, row.Status);
        Assert.Equal(expectedReason, row.SkipReason);
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == claimed.SendId);
        Assert.Equal(expectedStatus == "Skipped", send.CompletedAtUtc is not null);
    }

    // A retryable failure puts the erased row back to Pending, where the claim never takes it.
    [Fact]
    public async Task Settle_APendingRowWithNoSubscriber_IsSkippedAsErased()
    {
        var (claimed, _) = await ClaimThenEraseAsync();
        await using var ctx = fixture.CreateContext();
        Assert.True(await Sut(ctx).MarkFailedAsync(claimed, "server error", retryable: true));

        var settled = await Sut(ctx).SettleAsync();

        Assert.True(settled >= 1);

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Erased", row.SkipReason);
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == claimed.SendId)).CompletedAtUtc);
    }

    // ── The address a row was sent to ───────────────────────────────────────

    // A sign-in can move the subscriber to a new address while a row waits for a reclaim. Asking
    // Notify for the earlier attempt must use the address that attempt went to.
    [Fact]
    public async Task Reclaim_AfterTheSubscribersAddressChanged_KeepsTheAddressOfTheFirstAttempt()
    {
        var oldEmail = $"old-{Guid.NewGuid():N}@school.test";
        var followerId = await FollowerAsync(email: oldEmail);
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var first = Assert.Single(await ClaimAsync(Sut(ctx), 10));
        Assert.Equal(oldEmail, first.Email);
        await ctx.Subscribers.Where(s => s.Id == followerId).ExecuteUpdateAsync(
            set => set.SetProperty(s => s.EmailNormalised, $"new-{Guid.NewGuid():N}@school.test"));
        await AgeClaimsAsync(NotificationOutbox.SendingLease + TimeSpan.FromSeconds(1));

        var again = Assert.Single(await ClaimAsync(Sut(ctx), 10));

        Assert.Equal(first.RecipientId, again.RecipientId);
        Assert.Equal(oldEmail, again.Email);
        // Only a summary is skipped for a changed address. A page-change row goes on to the lookup.
        Assert.False(again.AddressChanged);
        Assert.False((await Sut(ctx).RecheckAsync(again))!.AddressChanged);
        await using var verify = Fresh();
        Assert.Equal(oldEmail, (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == first.RecipientId)).SentToEmail);
    }

    // A fresh attempt, after an attempt that Notify clearly refused, cannot have reached Notify,
    // so it goes to the subscriber's address now.
    [Fact]
    public async Task ARetryAfterAClearFailure_GoesToTheSubscribersCurrentAddress()
    {
        var followerId = await FollowerAsync(email: $"old-{Guid.NewGuid():N}@school.test");
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var first = Assert.Single(await ClaimAsync(Sut(ctx), 10));
        Assert.True(await Sut(ctx).MarkFailedAsync(first, "bad request", retryable: true));
        var newEmail = $"new-{Guid.NewGuid():N}@school.test";
        await ctx.Subscribers.Where(s => s.Id == followerId).ExecuteUpdateAsync(
            set => set.SetProperty(s => s.EmailNormalised, newEmail));
        await ctx.NotificationSendRecipients.Where(r => r.Id == first.RecipientId).ExecuteUpdateAsync(
            set => set.SetProperty(r => r.NextAttemptAtUtc, (DateTime?)null));

        var again = Assert.Single(await ClaimAsync(Sut(ctx), 10));

        Assert.Equal(first.RecipientId, again.RecipientId);
        Assert.Equal(newEmail, again.Email);
    }

    // Erasure leaves the address on a row a worker holds. However the worker settles the row, the
    // address goes with it.
    [Theory]
    [InlineData("Sent")]
    [InlineData("Skipped")]
    [InlineData("Failed")]
    [InlineData("Retried")]
    public async Task AnErasedRowTheWorkerSettles_KeepsNoAddress(string outcome)
    {
        var (claimed, _) = await ClaimThenEraseAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        Assert.True(outcome switch
        {
            "Sent" => await sut.MarkSentAsync(claimed, "notify-1", mocked: false),
            "Skipped" => await sut.MarkSkippedAsync(claimed, "Unsubscribed"),
            "Failed" => await sut.MarkFailedAsync(claimed, "bad address", retryable: false),
            _ => await sut.MarkFailedAsync(claimed, "server error", retryable: true)
        });

        await sut.SettleAsync();

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Null(row.SubscriberId);
        Assert.Null(row.SentToEmail);
    }

    // The address on a row is personal data. Erasure removes it from every row it no longer needs.
    [Fact]
    public async Task Erase_ForgetsTheAddressOnASentRow()
    {
        var email = $"sent-{Guid.NewGuid():N}@school.test";
        var followerId = await FollowerAsync(email: email);
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
        var claimed = Assert.Single(await ClaimAsync(Sut(ctx), 10));
        Assert.True(await Sut(ctx).MarkSentAsync(claimed, "notify-1", mocked: false));

        await using var eraseCtx = fixture.CreateContext();
        await new SubscriberErasureService(eraseCtx, TestRateLimiter.For(eraseCtx)).EraseAsync(followerId, false, "admin-sub");

        await using var verify = Fresh();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
        Assert.Null(row.SubscriberId);
        Assert.Null(row.SentToEmail);
    }

    // The worker that held an erased row died after the mailer logged the email. Once its lease
    // has passed, the settle pass removes that log row and the address on the recipient row.
    [Fact]
    public async Task Settle_AnErasedRowWhoseWorkerDied_RemovesTheEmailLogRowForTheAddress()
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        try
        {
            await WriteEmailLogRowAsync(email);
            await using var ctx = fixture.CreateContext();
            await ctx.NotificationSendRecipients.Where(r => r.Id == claimed.RecipientId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));

            await Sut(ctx).SettleAsync();

            await using var verify = Fresh();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
            var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
            Assert.Equal("Erased", row.SkipReason);
            Assert.Null(row.SentToEmail);
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // A throw on the email-log clean-up stands in for a worker that dies between the outcome and
    // its forget statements.
    private sealed class FailOnEmailLogCleanup : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("DELETE FROM", StringComparison.Ordinal)
            && command.CommandText.Contains("email_log_entries", StringComparison.Ordinal)
                ? throw new InvalidOperationException("worker died before the forget statements")
                : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    // The outcome and the forget statements commit together: a worker that dies in between leaves
    // the row still Sending, so the settle pass repairs it, instead of a finished row that keeps
    // the erased address and its email log row.
    [Fact]
    public async Task MarkSent_ForAnErasedRow_CommitsTheOutcomeAndTheForgetTogether()
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        try
        {
            await WriteEmailLogRowAsync(email);
            await using (var ctx = fixture.CreateRetryingContext(new FailOnEmailLogCleanup()))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => Sut(ctx).MarkSentAsync(claimed, "notify-1", mocked: false));
            }

            await using var verify = Fresh();
            Assert.Equal("Sending",
                (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId)).Status);
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // A finished row of an erased subscriber that still holds an address (the worker died after
    // the outcome but before the forget) is cleaned by the settle pass, log row included.
    [Theory]
    [InlineData("Sent")]
    [InlineData("Failed")]
    public async Task Settle_AFinishedRowWithNoSubscriberButAnAddress_IsCleaned(string status)
    {
        var (claimed, email) = await ClaimThenEraseAsync();
        try
        {
            await WriteEmailLogRowAsync(email);
            await using var ctx = fixture.CreateContext();
            await ctx.NotificationSendRecipients.Where(r => r.Id == claimed.RecipientId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, status)
                    .SetProperty(r => r.SentToEmail, email));

            await Sut(ctx).SettleAsync();

            await using var verify = Fresh();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
            var row = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == claimed.RecipientId);
            Assert.Equal(status, row.Status);
            Assert.Null(row.SentToEmail);
        }
        finally
        {
            await DeleteEmailLogRowsAsync(email);
        }
    }

    // ── The claim reaches only the work queue through its partial indexes ──

    private sealed class ClaimCommandCapture : DbCommandInterceptor
    {
        public string? Sql { get; private set; }
        public List<NpgsqlParameter> Parameters { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("WITH claimed AS", StringComparison.Ordinal))
            {
                Sql = command.CommandText;
                Parameters.Clear();
                Parameters.AddRange(command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()));
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Claim_ReadsTheWaitingAndInProgressRowsInOrder_WithoutSortingThem()
    {
        // History that the claim must not scan: many finished rows with an old claim time, one
        // per past send, which the full claimed_at_utc index would match for the in-progress branch.
        // Then a large backlog of waiting rows, one per send, so a plan that reads every waiting
        // row and sorts them costs much more than a plan that reads the oldest few in order.
        var follower = await FollowerAsync();
        await using (var seed = fixture.CreateContext())
        {
            await Sut(seed).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                WITH backlog AS (
                    INSERT INTO notification_sends
                        (id, kind, page_node_id, subject, created_at_utc, recipient_count)
                    SELECT gen_random_uuid(), 'PageChange', {_pageId}, 'Waiting send',
                           now() - interval '1 hour', 1
                    FROM generate_series(1, 2000)
                    RETURNING id)
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, attempts, created_at_utc)
                SELECT gen_random_uuid(), b.id, {follower}, 'Pending', 0,
                       now() - interval '1 hour' + random() * interval '1 hour'
                FROM backlog b
                """);
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                WITH history AS (
                    INSERT INTO notification_sends
                        (id, kind, page_node_id, subject, created_at_utc, recipient_count, completed_at_utc)
                    SELECT gen_random_uuid(), 'PageChange', {_pageId}, 'Old send',
                           now() - interval '30 days', 1, now() - interval '30 days'
                    FROM generate_series(1, 2000)
                    RETURNING id)
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, attempts, created_at_utc,
                     claimed_at_utc, sent_at_utc)
                SELECT gen_random_uuid(), h.id, {follower}, 'Sent', 1, now() - interval '30 days',
                       now() - interval '30 days', now() - interval '30 days'
                FROM history h
                """);
            await seed.Database.ExecuteSqlRawAsync("ANALYZE notification_sends, notification_send_recipients");
        }

        var capture = new ClaimCommandCapture();
        await using (var ctx = fixture.CreateRetryingContext(capture))
        {
            await Sut(ctx).ClaimAsync(10, int.MaxValue);
        }
        Assert.NotNull(capture.Sql);

        // Sequential scans off, so the plan shows which index each branch can use. A branch with
        // no usable index would fall back to a scan of the whole table or of the full index.
        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var off = new NpgsqlCommand("SET LOCAL enable_seqscan = off", conn, tx))
        {
            await off.ExecuteNonQueryAsync();
        }
        await using var explain = new NpgsqlCommand("EXPLAIN " + capture.Sql, conn, tx);
        explain.Parameters.AddRange(capture.Parameters.ToArray());
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) plan.Add(reader.GetString(0));
        }
        await tx.RollbackAsync();
        var text = string.Join(Environment.NewLine, plan);

        // Both branches read the one partial index on waiting and in-progress rows that is kept
        // in created_at_utc order, so the claim stops after the rows it takes. A plan that reads
        // every waiting row (through the settle's by-send index, or a bitmap of the two branch
        // indexes) must sort them all before the LIMIT, and shows a Sort on created_at_utc.
        Assert.Contains("ix_notification_send_recipients_in_flight_created_at", text);
        Assert.DoesNotMatch(@"Sort Key: r(_\d+)?\.created_at_utc", text);
        Assert.DoesNotContain("ix_notification_send_recipients_claimed_at_utc", text);
    }

    private sealed class SettleCompletionCapture : DbCommandInterceptor
    {
        public string? Sql { get; private set; }
        public List<NpgsqlParameter> Parameters { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SET completed_at_utc", StringComparison.Ordinal))
            {
                Sql = command.CommandText;
                Parameters.Clear();
                Parameters.AddRange(command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()));
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Settle_ChecksForRowsLeft_WithoutReadingTheRowsOfFinishedSends()
    {
        // History the settle must not read: many finished sends, each with a sent row. The open
        // send has one waiting row. Without a partial index on waiting and in-progress rows, the
        // check for rows left would read the full by-send unique index, one entry per email sent.
        var follower = await FollowerAsync();
        await using (var seed = fixture.CreateContext())
        {
            await Sut(seed).EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                WITH history AS (
                    INSERT INTO notification_sends
                        (id, kind, page_node_id, subject, created_at_utc, recipient_count, completed_at_utc)
                    SELECT gen_random_uuid(), 'PageChange', {_pageId}, 'Old send',
                           now() - interval '30 days', 1, now() - interval '30 days'
                    FROM generate_series(1, 2000)
                    RETURNING id)
                INSERT INTO notification_send_recipients
                    (id, notification_send_id, subscriber_id, status, attempts, created_at_utc,
                     claimed_at_utc, sent_at_utc)
                SELECT gen_random_uuid(), h.id, {follower}, 'Sent', 1, now() - interval '30 days',
                       now() - interval '30 days', now() - interval '30 days'
                FROM history h
                """);
            await seed.Database.ExecuteSqlRawAsync("ANALYZE notification_sends, notification_send_recipients");
        }

        var capture = new SettleCompletionCapture();
        await using (var ctx = fixture.CreateRetryingContext(capture))
        {
            await Sut(ctx).SettleAsync();
        }
        Assert.NotNull(capture.Sql);

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var off = new NpgsqlCommand("SET LOCAL enable_seqscan = off", conn, tx))
        {
            await off.ExecuteNonQueryAsync();
        }
        await using var explain = new NpgsqlCommand("EXPLAIN " + capture.Sql, conn, tx);
        explain.Parameters.AddRange(capture.Parameters.ToArray());
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) plan.Add(reader.GetString(0));
        }
        await tx.RollbackAsync();
        var text = string.Join(Environment.NewLine, plan);

        // Either partial index on waiting and in-progress rows serves the check. Both hold only
        // those rows, so the check never reads the rows of finished sends.
        Assert.Contains("ix_notification_send_recipients_in_flight", text);
        Assert.DoesNotContain("ux_notification_send_recipients_send_subscriber", text);
        Assert.DoesNotContain("Seq Scan on notification_send_recipients", text);
        Assert.Contains("ix_notification_sends_incomplete", text);
    }
}
