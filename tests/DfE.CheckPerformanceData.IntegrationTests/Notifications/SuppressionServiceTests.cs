using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Reviewing and lifting an automatic suppression. Lifting is address-wide, audited without the
/// address, and its next send is the proof it actually restored sending.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SuppressionServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"suppress-svc-{slug}", Title = "Suppression service page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private SuppressionService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task<Guid> SeedSuppressedAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        string? email = null, DateTime? suppressedAtUtc = null, string reason = "permanent-failure",
        bool signedIn = true)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null,
            EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = suppressedAtUtc ?? DateTime.UtcNow, SuppressionReason = reason
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Get_ReturnsTheSuppressedSubscriber_WithReasonAndDate()
    {
        await using var ctx = fixture.CreateContext();
        var at = new DateTime(2026, 11, 2, 9, 30, 0, DateTimeKind.Utc);
        var id = await SeedSuppressedAsync(ctx, suppressedAtUtc: at, reason: "complaint");

        var found = await Sut(ctx).GetAsync(id);

        Assert.NotNull(found);
        Assert.Equal(id, found!.SubscriberId);
        Assert.Equal("complaint", found.Reason);
        Assert.Equal(at, found.SuppressedAtUtc);
        Assert.True(found.SignedIn);
    }

    [Fact]
    public async Task Get_ReturnsNullForASubscriberWhoIsNotSuppressed()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedSuppressedAsync(ctx);
        await ctx.Subscribers.Where(s => s.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.SuppressedAtUtc, (DateTime?)null));

        Assert.Null(await Sut(ctx).GetAsync(id));
    }

    [Fact]
    public async Task Get_ReturnsNullForAnUnknownId()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task List_ReturnsSuppressedSubscribersNewestFirst_WithReasonAndDate()
    {
        await using var ctx = fixture.CreateContext();
        var older = await SeedSuppressedAsync(ctx, suppressedAtUtc: DateTime.UtcNow.AddHours(-2));
        var newer = await SeedSuppressedAsync(ctx, suppressedAtUtc: DateTime.UtcNow.AddHours(-1));

        var page = await Sut(ctx).ListAsync(1, 50);

        var ids = page.Items.Select(s => s.SubscriberId).ToList();
        Assert.True(ids.IndexOf(newer) < ids.IndexOf(older));
        var newerRow = page.Items.Single(s => s.SubscriberId == newer);
        Assert.Equal("permanent-failure", newerRow.Reason);
        Assert.True(newerRow.SignedIn);
    }

    [Fact]
    public async Task List_Pages()
    {
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < 3; i++) await SeedSuppressedAsync(ctx, suppressedAtUtc: DateTime.UtcNow.AddMinutes(-i));

        var firstPage = await Sut(ctx).ListAsync(1, 2);
        Assert.Equal(2, firstPage.Items.Count);
    }

    [Fact]
    public async Task Count_CountsOnlySuppressedRows()
    {
        await using var ctx = fixture.CreateContext();
        var before = await Sut(ctx).CountAsync();
        await SeedSuppressedAsync(ctx);
        var mailableId = Guid.NewGuid();
        _subscriberIds.Add(mailableId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = mailableId, UserSub = $"dsi-{mailableId:N}", EmailNormalised = $"{mailableId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var after = await Sut(ctx).CountAsync();

        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task Count_CountsDistinctAddresses_NotRows_AgreeingWithTheDashboardTile()
    {
        await using var ctx = fixture.CreateContext();
        var before = await Sut(ctx).CountAsync();
        var shared = $"shared-{Guid.NewGuid():N}@school.test";

        // Two rows, same mailbox: the dashboard tile counts this address once, so the admin
        // screen that lists and lifts suppressions must agree with it, not double it.
        await SeedSuppressedAsync(ctx, email: shared, signedIn: true);
        await SeedSuppressedAsync(ctx, email: shared, signedIn: false);

        var after = await Sut(ctx).CountAsync();

        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task Unsuppress_ClearsEveryRowForTheAddress_AndStampsClearedAt()
    {
        await using var ctx = fixture.CreateContext();
        var sharedEmail = $"shared-lift-{Guid.NewGuid():N}@school.test";
        var rowA = await SeedSuppressedAsync(ctx, sharedEmail);
        var rowB = await SeedSuppressedAsync(ctx, sharedEmail, signedIn: false);

        var result = await Sut(ctx).UnsuppressAsync(rowA, "admin-sub");

        Assert.Equal(UnsuppressOutcome.Lifted, result.Outcome);
        await using var verify = fixture.CreateContext();
        var a = await verify.Subscribers.SingleAsync(s => s.Id == rowA);
        var b = await verify.Subscribers.SingleAsync(s => s.Id == rowB);
        Assert.Null(a.SuppressedAtUtc);
        Assert.Null(a.SuppressionReason);
        Assert.NotNull(a.SuppressionClearedAtUtc);
        Assert.Null(b.SuppressedAtUtc);
        Assert.NotNull(b.SuppressionClearedAtUtc);
    }

    [Fact]
    public async Task Unsuppress_CalledOnTheAddressesNonSuppressedRow_StillLiftsTheOtherRow()
    {
        // The person page is routed by the address's lowest id, which need not be the row a
        // bounce landed on — two DfE Sign-in accounts sharing one mailbox is the concrete case.
        // Calling with that row's own id must still find and lift the address's suppressed row.
        await using var ctx = fixture.CreateContext();
        var sharedEmail = $"non-suppressed-caller-{Guid.NewGuid():N}@school.test";
        var suppressedRow = await SeedSuppressedAsync(ctx, sharedEmail);

        var notSuppressedId = Guid.NewGuid();
        _subscriberIds.Add(notSuppressedId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = notSuppressedId, UserSub = $"dsi-{notSuppressedId:N}", EmailNormalised = sharedEmail,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = null, SuppressionReason = null
        });
        await ctx.SaveChangesAsync();

        var result = await Sut(ctx).UnsuppressAsync(notSuppressedId, "admin-sub");

        Assert.Equal(UnsuppressOutcome.Lifted, result.Outcome);
        await using var verify = fixture.CreateContext();
        var lifted = await verify.Subscribers.SingleAsync(s => s.Id == suppressedRow);
        Assert.Null(lifted.SuppressedAtUtc);
        Assert.NotNull(lifted.SuppressionClearedAtUtc);
    }

    [Fact]
    public async Task Unsuppress_WritesAnAuditEntryPerRow_WithTheAdminUserAndNoAddress()
    {
        await using var ctx = fixture.CreateContext();
        var email = $"audit-lift-{Guid.NewGuid():N}@school.test";
        var subscriberId = await SeedSuppressedAsync(ctx, email);

        await Sut(ctx).UnsuppressAsync(subscriberId, "admin-sub");

        await using var verify = fixture.CreateContext();
        var audit = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Unsuppress" && a.EntityId == subscriberId.ToString());
        Assert.Equal("admin-sub", audit.UserId);
        Assert.DoesNotContain('@', audit.OldValues ?? string.Empty);
        Assert.Contains("permanent-failure", audit.OldValues);
    }

    [Fact]
    public async Task Unsuppress_RestoresSendingOnTheNextSend()
    {
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSuppressedAsync(ctx);
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        await Sut(ctx).UnsuppressAsync(subscriberId, "admin-sub");

        await using var enqueueCtx = fixture.CreateContext();
        var sendId = await new NotificationOutbox(enqueueCtx)
            .EnqueuePageChangeAsync(_pageId, "Page updated", null, "editor", null);

        Assert.NotNull(sendId);
        var wroteRow = await enqueueCtx.NotificationSendRecipients
            .AnyAsync(r => r.NotificationSendId == sendId && r.SubscriberId == subscriberId);
        Assert.True(wroteRow);

        await enqueueCtx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId).ExecuteDeleteAsync();
        await enqueueCtx.NotificationSends.Where(s => s.Id == sendId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Unsuppress_CalledConcurrentlyForTheSameAddress_WritesExactlyOneAuditPerRow()
    {
        var email = $"concurrent-lift-{Guid.NewGuid():N}@school.test";
        await using var seed = fixture.CreateContext();
        var rowA = await SeedSuppressedAsync(seed, email);
        var rowB = await SeedSuppressedAsync(seed, email, signedIn: false);

        // A third, plain ADO.NET connection holds the address locked so both calls below are still
        // genuinely in flight when it releases. EF's own retrying execution strategy refuses a
        // user-managed transaction, hence going around it here. Released only once both calls are
        // confirmed actually queued behind it (polled, not assumed from a fixed delay) — a fixed
        // delay only ever proves the calls were scheduled back to back, not that they overlapped
        // inside the database, so a regression that stopped them overlapping would still go green.
        await using var lockConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await lockConnection.OpenAsync();
        await using var lockTx = await lockConnection.BeginTransactionAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT id FROM subscribers WHERE email_normalised = @email AND suppressed_at_utc IS NOT NULL FOR UPDATE",
            lockConnection, lockTx))
        {
            lockCommand.Parameters.AddWithValue("email", email);
            await using var reader = await lockCommand.ExecuteReaderAsync();
        }

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        var taskA = Sut(ctxA).UnsuppressAsync(rowA, "admin-a");
        var taskB = Sut(ctxB).UnsuppressAsync(rowB, "admin-b");

        await WaitUntilWaitingOnSubscribersAsync(expectedWaiters: 2);
        await lockTx.CommitAsync();

        var resultA = await taskA;
        var resultB = await taskB;

        // Exactly one of the two overlapping calls does the actual lift; the other, once it gets the
        // lock, finds nothing left suppressed for the address and writes nothing.
        Assert.Equal(1, new[] { resultA.Outcome, resultB.Outcome }.Count(o => o == UnsuppressOutcome.Lifted));
        Assert.Equal(1, new[] { resultA.Outcome, resultB.Outcome }.Count(o => o == UnsuppressOutcome.NothingToLift));

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Unsuppress" && a.EntityId == rowA.ToString()));
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Unsuppress" && a.EntityId == rowB.ToString()));
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == rowA)).SuppressedAtUtc);
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == rowB)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Unsuppress_LocksEveryRowForTheAddress_NotJustTheCurrentlySuppressedOnes()
    {
        // Two rows share an address: rowA is suppressed (what the lift is asked to clear), rowB is
        // not — the shape a re-address or a second signed-in account can leave behind. A raw
        // connection holds a lock on rowB specifically, the row with nothing to lift. If
        // UnsuppressAsync only locks currently-suppressed rows, it never needs rowB's lock and
        // completes without ever touching it — the exact gap that lets a concurrent suppression of
        // rowB race past the lift unlocked. If it locks every row sharing the address, it must
        // queue behind this hold regardless of rowB's own state.
        var email = $"lock-scope-{Guid.NewGuid():N}@school.test";
        await using var seed = fixture.CreateContext();
        var rowA = await SeedSuppressedAsync(seed, email);
        var rowB = Guid.NewGuid();
        _subscriberIds.Add(rowB);
        seed.Subscribers.Add(new Subscriber
        {
            Id = rowB, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();

        await using var holdConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holdConnection.OpenAsync();
        await using var holdTx = await holdConnection.BeginTransactionAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT id FROM subscribers WHERE id = @id FOR UPDATE", holdConnection, holdTx))
        {
            lockCommand.Parameters.AddWithValue("id", rowB);
            await using var reader = await lockCommand.ExecuteReaderAsync();
        }

        await using var ctx = fixture.CreateContext();
        var liftTask = Sut(ctx).UnsuppressAsync(rowA, "admin-sub");

        var completedWithoutWaitingOnRowB =
            await Task.WhenAny(liftTask, Task.Delay(TimeSpan.FromMilliseconds(2000))) == liftTask;
        Assert.False(completedWithoutWaitingOnRowB,
            "UnsuppressAsync completed without ever needing rowB's lock — it is not locking every row for the address");

        await holdTx.CommitAsync();

        Assert.Equal(UnsuppressOutcome.Lifted, (await liftTask).Outcome);
    }

    // Polls pg_stat_activity for at least the given number of backends genuinely blocked waiting
    // for a lock on subscribers, rather than trusting a fixed delay to mean a task has reached that
    // point. Bounded so a real regression fails the test instead of hanging it.
    private async Task WaitUntilWaitingOnSubscribersAsync(int expectedWaiters)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%subscribers%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting >= expectedWaiters) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"Timed out waiting for {expectedWaiters} backend(s) blocked on subscribers");
    }

    [Fact]
    public async Task Unsuppress_NotSuppressedOrUnknown_ReturnsFalse_AndWritesNoAudit()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Equal(UnsuppressOutcome.NothingToLift,
            (await Sut(ctx).UnsuppressAsync(Guid.NewGuid(), "admin-sub")).Outcome);

        var mailableId = Guid.NewGuid();
        _subscriberIds.Add(mailableId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = mailableId, UserSub = $"dsi-{mailableId:N}", EmailNormalised = $"{mailableId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        Assert.Equal(UnsuppressOutcome.NothingToLift,
            (await Sut(ctx).UnsuppressAsync(mailableId, "admin-sub")).Outcome);
        Assert.False(await ctx.AuditEntries.AnyAsync(
            a => a.EntityId == mailableId.ToString() && a.Action == "Unsuppress"));
    }

    [Fact]
    public async Task Unsuppress_AnyRowOnTheAddressIsBlocked_RefusesAndLiftsNothing()
    {
        // The blocked row itself carries no bounce, so it would never appear as the row an admin
        // clicked "turn back on" from — but it shares the address with one that does, the shape an
        // erase-keep followed by a fresh sign-in leaves behind.
        var email = $"blocked-refuse-{Guid.NewGuid():N}@school.test";
        await using var ctx = fixture.CreateContext();
        var blockedId = Guid.NewGuid();
        _subscriberIds.Add(blockedId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = blockedId, UserSub = null, EmailNormalised = email, Origin = "Blocked",
            ConfirmedAtUtc = null, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "manual"
        });
        var signedInId = Guid.NewGuid();
        _subscriberIds.Add(signedInId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = signedInId, UserSub = $"dsi-{signedInId:N}", EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();
        var auditsBefore = await ctx.AuditEntries.CountAsync(a => a.Action == "Unsuppress");

        var result = await Sut(ctx).UnsuppressAsync(signedInId, "admin-sub");

        Assert.Equal(UnsuppressOutcome.RefusedBlocked, result.Outcome);
        Assert.Equal(email, result.Email);
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == blockedId)).SuppressedAtUtc);
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == signedInId)).SuppressedAtUtc);
        Assert.Equal(auditsBefore, await verify.AuditEntries.CountAsync(a => a.Action == "Unsuppress"));
    }

    // Confirms the reconciler's un-suppress boundary end to end: three temporary failures before a
    // lift must not count towards three after it.
    [Fact]
    public async Task Reconcile_AfterUnsuppress_OldTemporaryFailuresDoNotCount()
    {
        var now = DateTime.UtcNow;
        var currentUser = Substitute.For<DfE.CheckPerformanceData.Application.CurrentUser.ICurrentUserService>();
        currentUser.UserId.Returns("rules-engine-worker");

        await using var ctx = fixture.CreateContext();
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = now, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        (Guid SendId, string MessageId) SeedOne(DateTime sentAtUtc)
        {
            var sendId = Guid.NewGuid();
            var messageId = Guid.NewGuid().ToString();
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
                CreatedAtUtc = sentAtUtc, RecipientCount = 1
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = "Sent", CreatedAtUtc = sentAtUtc, SentAtUtc = sentAtUtc,
                NotifyMessageId = messageId, Attempts = 1, SentToEmail = $"{subscriberId:N}@school.test"
            });
            return (sendId, messageId);
        }

        var (send1, msg1) = SeedOne(now.AddHours(-3));
        var (send2, msg2) = SeedOne(now.AddHours(-2));
        var (send3, msg3) = SeedOne(now.AddHours(-1));
        await ctx.SaveChangesAsync();

        var client = new RecordingClient();
        client.Statuses[send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)];
        client.Statuses[send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.TemporaryFailure, now)];
        client.Statuses[send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, now)];

        var reconciler = new DeliveryStatusReconciler(
            ctx, client, currentUser, Microsoft.Extensions.Logging.Abstractions.NullLogger<DeliveryStatusReconciler>.Instance);
        await reconciler.ReconcileDueAsync(now);

        await using (var check = fixture.CreateContext())
        {
            Assert.NotNull((await check.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
        }

        await Sut(ctx).UnsuppressAsync(subscriberId, "admin-sub");

        var pass2 = now.AddMinutes(11);
        var (send4, msg4) = SeedOne(pass2.AddMinutes(-1));
        await ctx.SaveChangesAsync();
        client.Statuses[send4.ToString()] = [new NotifyMessageStatus(msg4, NotifyDeliveryStatus.TemporaryFailure, pass2)];

        await reconciler.ReconcileDueAsync(pass2);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // ── SuppressAsync (a manual turn-off) ─────────────────────────────────────

    private async Task<Guid> SeedMailableAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Suppress_Manual_SuppressesEveryRowOnTheAddress_OneAuditEachNoAddress()
    {
        var sharedEmail = $"manual-{Guid.NewGuid():N}@school.test";
        await using var ctx = fixture.CreateContext();
        var first = await SeedMailableAsync(ctx, sharedEmail);
        var second = await SeedMailableAsync(ctx, sharedEmail);

        var suppressed = await Sut(ctx).SuppressAsync(first, "admin-sub");

        Assert.Equal(SuppressOutcome.Suppressed, suppressed);
        await using var verify = fixture.CreateContext();
        var firstRow = await verify.Subscribers.SingleAsync(s => s.Id == first);
        var secondRow = await verify.Subscribers.SingleAsync(s => s.Id == second);
        Assert.Equal("manual", firstRow.SuppressionReason);
        Assert.Equal("manual", secondRow.SuppressionReason);

        var audits = await verify.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Suppress"
                && (a.EntityId == first.ToString() || a.EntityId == second.ToString()))
            .ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.DoesNotContain('@', a.NewValues ?? string.Empty));
    }

    [Fact]
    public async Task Suppress_AlreadySuppressed_WritesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedSuppressedAsync(ctx, reason: "manual");
        var auditsBefore = await ctx.AuditEntries.CountAsync(a => a.Action == "Suppress");

        var result = await Sut(ctx).SuppressAsync(id, "admin-sub");

        Assert.Equal(SuppressOutcome.NothingToDo, result);
        await using var verify = fixture.CreateContext();
        Assert.Equal(auditsBefore, await verify.AuditEntries.CountAsync(a => a.Action == "Suppress"));
    }

    [Fact]
    public async Task Suppress_WhenTheAddressIsNotTheOneTheOperatorSaw_WritesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedMailableAsync(ctx);

        var result = await Sut(ctx).SuppressAsync(id, "admin-sub", expectedEmail: "someone-else@school.test");

        Assert.Equal(SuppressOutcome.AddressChanged, result);
        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == id)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Unsuppress_WhenTheAddressIsNotTheOneTheOperatorSaw_WritesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedSuppressedAsync(ctx, reason: "manual");

        var result = await Sut(ctx).UnsuppressAsync(id, "admin-sub", expectedEmail: "someone-else@school.test");

        Assert.Equal(UnsuppressOutcome.AddressChanged, result.Outcome);
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == id)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Unsuppress_WhenTheExpectedAddressMatches_Lifts()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedSuppressedAsync(ctx, reason: "manual");
        var email = await ctx.Subscribers.Where(s => s.Id == id).Select(s => s.EmailNormalised).SingleAsync();

        var result = await Sut(ctx).UnsuppressAsync(id, "admin-sub", expectedEmail: email);

        Assert.Equal(UnsuppressOutcome.Lifted, result.Outcome);
    }

    [Fact]
    public async Task ThenUnsuppress_RestoresMailing_AndKeepsSubscriptions()
    {
        await using var ctx = fixture.CreateContext();
        var id = await SeedMailableAsync(ctx);
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        await Sut(ctx).SuppressAsync(id, "admin-sub");
        await using var ctx2 = fixture.CreateContext();
        await Sut(ctx2).UnsuppressAsync(id, "admin-sub");

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == id)).SuppressedAtUtc);
        Assert.True(await verify.PageSubscriptions.AnyAsync(s => s.SubscriberId == id));
    }

    [Fact]
    public async Task CountManual_IsAddressLevel()
    {
        var sharedEmail = $"manual-count-{Guid.NewGuid():N}@school.test";
        await using var ctx = fixture.CreateContext();
        var first = await SeedMailableAsync(ctx, sharedEmail);
        await SeedMailableAsync(ctx, sharedEmail);

        var before = await Sut(ctx).CountManualAsync();
        await Sut(ctx).SuppressAsync(first, "admin-sub");

        await using var verify = fixture.CreateContext();
        Assert.Equal(before + 1, await Sut(verify).CountManualAsync());
    }

    private sealed class RecordingClient : INotifyDeliveryStatusClient
    {
        public Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
            string notifyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<NotifyMessageStatus?>(null);

        public readonly Dictionary<string, List<NotifyMessageStatus>> Statuses = new();

        public Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
            string reference, string? olderThanId, CancellationToken cancellationToken = default)
        {
            if (!Statuses.TryGetValue(reference, out var all) || all.Count == 0)
                return Task.FromResult(new NotifyStatusPage([], false));

            return Task.FromResult(new NotifyStatusPage(all, false));
        }
    }
}
