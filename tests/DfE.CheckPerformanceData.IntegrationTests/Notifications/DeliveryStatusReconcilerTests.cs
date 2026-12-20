using System.Collections.Concurrent;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The AC core: claims due sends, pages Notify by reference, records what it learns, and
/// suppresses addresses the evidence actually supports — an address at a time, derived from the
/// rows rather than counted, and safe under two overlapping passes.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DeliveryStatusReconcilerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    public async Task InitializeAsync()
    {
        _currentUser.UserId.Returns("rules-engine-worker");
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"reconcile-{slug}", Title = "Reconcile page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // audit_entries is append-only at the database level (see AuditEntryConfiguration) — rows
        // this test writes are left in place, exactly like every other test that audits a
        // suppression or an export.
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private DeliveryStatusReconciler Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, INotifyDeliveryStatusClient client) =>
        new(ctx, client, _currentUser, NullLogger<DeliveryStatusReconciler>.Instance);

    // ── Seed helpers ────────────────────────────────────────────────────────

    private async Task<Guid> SeedSubscriberAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        string? email = null, DateTime? suppressionClearedAtUtc = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressionClearedAtUtc = suppressionClearedAtUtc
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // Seeds one send with one already-sent recipient. Returns the send id and Notify's message id
    // for it. CompletedAtUtc is stamped non-null by default, as a real drained send would be, so
    // the technical-failure re-queue tests can see it cleared back to null.
    private async Task<(Guid SendId, string MessageId)> SeedSendAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, Guid subscriberId,
        DateTime sentAtUtc, int attempts = 1, DateTime? cancelledAtUtc = null, bool completed = true)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        // The address the email went to, which the claim stores on the row.
        var sentTo = await ctx.Subscribers.Where(s => s.Id == subscriberId)
            .Select(s => s.EmailNormalised).SingleAsync();
        var messageId = Guid.NewGuid().ToString();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = sentAtUtc, RecipientCount = 1, CancelledAtUtc = cancelledAtUtc,
            CompletedAtUtc = completed ? sentAtUtc : null
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Sent", CreatedAtUtc = sentAtUtc, SentAtUtc = sentAtUtc,
            NotifyMessageId = messageId, Attempts = attempts, SentToEmail = sentTo
        });
        await ctx.SaveChangesAsync();
        return (sendId, messageId);
    }

    // Adds a second, still-draining recipient to a send (no message id, no sent time).
    private async Task AddPendingRecipientAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, Guid sendId)
    {
        var subscriberId = await SeedSubscriberAsync(ctx);
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Pending", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<(Guid SendId, List<(Guid SubscriberId, string Email, string MessageId)> Recipients)> SeedBulkSendAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, int count, DateTime sentAtUtc)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = sentAtUtc, RecipientCount = count
        });

        var recipients = new List<(Guid, string, string)>();
        for (var i = 0; i < count; i++)
        {
            var subscriberId = Guid.NewGuid();
            _subscriberIds.Add(subscriberId);
            var email = $"{subscriberId:N}@school.test";
            var messageId = Guid.NewGuid().ToString();
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = email,
                Origin = "SignedIn", ConfirmedAtUtc = sentAtUtc, CreatedAtUtc = sentAtUtc
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = "Sent", CreatedAtUtc = sentAtUtc, SentAtUtc = sentAtUtc,
                NotifyMessageId = messageId, Attempts = 1, SentToEmail = email
            });
            recipients.Add((subscriberId, email, messageId));
        }
        await ctx.SaveChangesAsync();
        return (sendId, recipients);
    }

    // Holds every reference's queued statuses; newest-first, paged 250 at a time exactly like the
    // real client. A reference with no entry returns an empty page (nothing outstanding resolves).
    private sealed class RecordingStatusClient : INotifyDeliveryStatusClient
    {
        public readonly Dictionary<string, NotifyMessageStatus?> ById = new();
        public readonly ConcurrentQueue<string> ByIdCalls = new();

        public Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
            string notifyId, CancellationToken cancellationToken = default)
        {
            ByIdCalls.Enqueue(notifyId);
            return Task.FromResult(ById.GetValueOrDefault(notifyId));
        }

        public readonly Dictionary<string, List<NotifyMessageStatus>> Statuses = new();
        public readonly ConcurrentQueue<(string Reference, string? OlderThanId)> Calls = new();
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;
        private int _answered;

        /// <summary>Runs before each page is answered, with the number of the call (from 1).</summary>
        public Func<int, Task>? BeforeAnswer { get; set; }
        private readonly ConcurrentDictionary<string, Exception> _throwFor = new();

        public void ThrowFor(string reference, Exception ex) => _throwFor[reference] = ex;

        public async Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
            string reference, string? olderThanId, CancellationToken cancellationToken = default)
        {
            Calls.Enqueue((reference, olderThanId));
            if (BeforeAnswer is not null) await BeforeAnswer(Interlocked.Increment(ref _answered));

            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);

            if (_throwFor.TryGetValue(reference, out var ex)) throw ex;

            if (!Statuses.TryGetValue(reference, out var all) || all.Count == 0)
                return new NotifyStatusPage([], false);

            var startIndex = 0;
            if (olderThanId is not null)
            {
                var cursor = all.FindIndex(m => m.Id == olderThanId);
                startIndex = cursor >= 0 ? cursor + 1 : all.Count;
            }

            var page = all.Skip(startIndex).Take(250).ToList();
            var hasMore = page.Count == 250 && startIndex + 250 < all.Count;
            return new NotifyStatusPage(page, hasMore);
        }
    }

    // ── Operational limits ──────────────────────────────────────────────

    // A clock whose elapsed time the test moves by hand, so a pass can "run long" without sleeping.
    private sealed class StepClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    // A long send can outlast the lease its claim set. The send being reconciled renews its own
    // lease before each page, so another replica does not take it while it is being paged.
    [Fact]
    public async Task Reconcile_RenewsTheLeaseOfTheSendItIsPaging()
    {
        var now = DateTime.UtcNow;
        var clock = new StepClock();
        await using var ctx = fixture.CreateContext();
        var (sendId, recipients) = await SeedBulkSendAsync(ctx, 600, now.AddHours(-1));
        var client = new RecordingStatusClient();
        client.Statuses[sendId.ToString()] = recipients
            .Select(r => new NotifyMessageStatus(r.MessageId, NotifyDeliveryStatus.Delivered, now)).ToList();
        DateTime? leaseOnSecondPage = null;
        client.BeforeAnswer = async call =>
        {
            if (call == 1) clock.Advance(TimeSpan.FromMinutes(8));
            if (call == 2)
            {
                await using var read = fixture.CreateContext();
                leaseOnSecondPage = await read.NotificationSends.Where(s => s.Id == sendId)
                    .Select(s => s.DeliveryNextCheckAtUtc).SingleAsync();
            }
        };

        await new DeliveryStatusReconciler(ctx, client, _currentUser, NullLogger<DeliveryStatusReconciler>.Instance, clock)
            .ReconcileDueAsync(now);

        // The claim leased it until about now + 10 minutes. After 8 minutes of paging, the renewed
        // lease runs to about now + 18 minutes.
        Assert.NotNull(leaseOnSecondPage);
        Assert.True(leaseOnSecondPage > now.AddMinutes(15), $"The lease was {leaseOnSecondPage:O}.");
    }

    private async Task SeedDueHeldSendsAsync(int count)
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        for (var i = 0; i < count; i++)
        {
            var sendId = Guid.NewGuid();
            _sendIds.Add(sendId);
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Held send",
                CreatedAtUtc = now.AddHours(-2).AddSeconds(i), RecipientCount = 1
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = "Pending", CreatedAtUtc = now.AddHours(-2)
            });
        }
        await ctx.SaveChangesAsync();
    }

    private sealed class CapturingLogger : ILogger<DeliveryStatusReconciler>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    // A pass examines at most 100 sends. Exactly 100 due sends is a full pass, not a backlog.
    [Fact]
    public async Task Reconcile_ExactlyAFullPassOfDueSends_DoesNotWarnThatItIsBehind()
    {
        await SeedDueHeldSendsAsync(100);
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();

        await new DeliveryStatusReconciler(ctx, new RecordingStatusClient(), _currentUser, logger)
            .ReconcileDueAsync(DateTime.UtcNow);

        Assert.DoesNotContain(logger.Warnings, w => w.Contains("is behind", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconcile_MoreDueSendsThanAPassExamines_WarnsThatItIsBehind()
    {
        await SeedDueHeldSendsAsync(101);
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();

        await new DeliveryStatusReconciler(ctx, new RecordingStatusClient(), _currentUser, logger)
            .ReconcileDueAsync(DateTime.UtcNow);

        Assert.Contains(logger.Warnings, w => w.Contains("is behind", StringComparison.Ordinal));
    }

    // ── Call volume ──────────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_600RecipientSend_MakesExactlyThreeApiCalls()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var (sendId, recipients) = await SeedBulkSendAsync(ctx, 600, now.AddHours(-1));
        client.Statuses[sendId.ToString()] =
            recipients.Select(r => new NotifyMessageStatus(r.MessageId, NotifyDeliveryStatus.Delivered, now)).ToList();

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(3, client.Calls.Count(c => c.Reference == sendId.ToString()));
        var calls = client.Calls.Where(c => c.Reference == sendId.ToString()).ToList();
        Assert.Null(calls[0].OlderThanId);
        Assert.NotNull(calls[1].OlderThanId);
        Assert.NotNull(calls[2].OlderThanId);

        await using var verify = fixture.CreateContext();
        Assert.Equal(600, await verify.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == sendId && r.DeliveryStatus == NotifyDeliveryStatus.Delivered
              && r.DeliveryStatusAtUtc != null));
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
    }

    [Fact]
    public async Task Reconcile_StopsOnceEveryOutstandingIdIsMatched()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var (sendId, recipients) = await SeedBulkSendAsync(ctx, 500, now.AddHours(-1));
        client.Statuses[sendId.ToString()] =
            recipients.Select(r => new NotifyMessageStatus(r.MessageId, NotifyDeliveryStatus.Delivered, now)).ToList();

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(2, client.Calls.Count(c => c.Reference == sendId.ToString()));
    }

    // Once the outstanding message has been seen, still being sent, there is nothing more to find
    // for it in this pass, so the pass stops paging.
    [Fact]
    public async Task Reconcile_AMessageStillBeingSent_DoesNotKeepThePassPaging()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] =
            [new NotifyMessageStatus(messageId, "sending", null),
             .. Enumerable.Range(0, 300).Select(_ =>
                 new NotifyMessageStatus(Guid.NewGuid().ToString(), NotifyDeliveryStatus.Delivered, now))];

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(1, client.Calls.Count(c => c.Reference == sendId.ToString()));
    }

    // More sends are due than one batch takes. The pass claims further batches while each comes
    // back full, so a backlog does not wait a whole run for every twenty sends.
    [Fact]
    public async Task Reconcile_MoreDueSendsThanOneBatch_AreAllExaminedInOnePass()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var sendIds = new List<Guid>();
        for (var i = 0; i < 45; i++)
        {
            var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2).AddSeconds(i));
            sendIds.Add(sendId);
            client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];
        }

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.All(sendIds, id => Assert.Contains(client.Calls, c => c.Reference == id.ToString()));
    }

    // A send whose rows all failed has nothing to ask Notify. It is finished with at the start of
    // the pass, without a claim slot or a call.
    [Fact]
    public async Task Reconcile_ASendWithNothingOutstanding_IsFinishedWithoutACall()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, _) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Failed").SetProperty(r => r.NotifyMessageId, (string?)null));

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
        Assert.DoesNotContain(client.Calls, c => c.Reference == sendId.ToString());
    }

    // A response that never runs out of pages (a cursor that never advances, or a genuine change in
    // Notify's own paging) must not turn this into an unbounded loop.
    [Fact]
    public async Task Reconcile_AResponseThatNeverStopsClaimingMorePages_StopsAtTheCeiling()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        _ = messageId;

        var client = new RunawayStatusClient();

        await Sut(ctx, client).ReconcileDueAsync(now);

        // One attempt on the send: ceil(1 / 250) + 2 == 3.
        Assert.Equal(3, client.Calls);
    }

    // A large send where almost everything has already resolved must still be able to reach the
    // handful of messages still outstanding, however far down Notify's own newest-first list they
    // sit — the page ceiling has to be sized from what Notify could return for the whole send, not
    // from how few messages are still outstanding.
    [Fact]
    public async Task Reconcile_ALargeSendMostlyAlreadyResolved_StillReachesTheOldestOutstandingMessages()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var (sendId, recipients) = await SeedBulkSendAsync(ctx, 1000, now.AddHours(-1));

        // The first 995 (by seed order, standing in for "already resolved on an earlier pass") are
        // marked resolved directly in the database, so the reconciler's own outstanding query
        // excludes them — only the last 5 are still live and worth Notify asking about. Notify is
        // given the full 1000-message history for the send, newest first, with those same 5 as the
        // oldest entries — the last page a 250-per-page walk reaches.
        var alreadyResolvedIds = recipients.Take(995).Select(r => r.MessageId).ToList();
        await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && alreadyResolvedIds.Contains(r.NotifyMessageId!))
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.DeliveryStatus, NotifyDeliveryStatus.Delivered)
                .SetProperty(r => r.DeliveryStatusAtUtc, now));

        var stillOutstanding = recipients.Skip(995).ToList();
        var client = new RecordingStatusClient();
        client.Statuses[sendId.ToString()] = recipients
            .Select(r => new NotifyMessageStatus(r.MessageId, NotifyDeliveryStatus.Delivered, now))
            .ToList();

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        foreach (var recipient in stillOutstanding)
        {
            var row = await verify.NotificationSendRecipients
                .SingleAsync(r => r.NotificationSendId == sendId && r.NotifyMessageId == recipient.MessageId);
            Assert.Equal(NotifyDeliveryStatus.Delivered, row.DeliveryStatus);
        }
    }

    // Always returns one page of a message the reconciler is not waiting on, with HasMore = true
    // regardless of what it is asked for — an API that never signals it has run out.
    private sealed class RunawayStatusClient : INotifyDeliveryStatusClient
    {
        public Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
            string notifyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<NotifyMessageStatus?>(null);

        public int Calls { get; private set; }

        public Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
            string reference, string? olderThanId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new NotifyStatusPage(
                [new NotifyMessageStatus(Guid.NewGuid().ToString(), NotifyDeliveryStatus.Delivered, DateTime.UtcNow)],
                true));
        }
    }

    // A cursor that genuinely never advances is a narrower case than RunawayStatusClient above: a
    // different random message id every call still looks like forward progress to the ceiling
    // guard, so that fake only proves the ceiling stops a walk. This one returns the exact same
    // page every time, so the walk must be stopped by noticing the cursor is unchanged, one page
    // sooner than the ceiling would have caught it.
    [Fact]
    public async Task Reconcile_ACursorThatNeverAdvances_StopsAsSoonAsItRepeats()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        _ = messageId;

        var client = new StuckCursorStatusClient();

        await Sut(ctx, client).ReconcileDueAsync(now);

        // First call sees the page and sets the cursor to its message's id; the second call gets
        // the identical page back, so the cursor comparison trips before a third call ever happens.
        Assert.Equal(2, client.Calls);
    }

    private sealed class StuckCursorStatusClient : INotifyDeliveryStatusClient
    {
        public Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
            string notifyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<NotifyMessageStatus?>(null);

        private readonly NotifyMessageStatus _fixedMessage =
            new(Guid.NewGuid().ToString(), NotifyDeliveryStatus.Delivered, DateTime.UtcNow);

        public int Calls { get; private set; }

        public Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
            string reference, string? olderThanId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new NotifyStatusPage([_fixedMessage], true));
        }
    }

    // ── Permanent failure ────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_PermanentFailure_SuppressesTheSubscriberAndRecordsTheStatus()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, recipient.DeliveryStatus);

        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == subscriberId);
        Assert.NotNull(subscriber.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.PermanentFailure, subscriber.SuppressionReason);

        var audit = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Suppress" && a.EntityId == subscriberId.ToString());
        Assert.DoesNotContain('@', audit.NewValues ?? string.Empty);
        Assert.DoesNotContain('@', audit.OldValues ?? string.Empty);
    }

    // Notify says which address it sent to. A sign-in can move the subscriber to a new address
    // after the send, and a bounce from the old mailbox is no evidence against the new one.
    [Fact]
    public async Task Reconcile_ABounceFromTheAddressTheEmailWentTo_DoesNotSuppressTheSubscribersNewAddress()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] =
        [
            new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now,
                $"old-{Guid.NewGuid():N}@school.test")
        ];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure,
            (await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId)).DeliveryStatus);
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_ABounceThatNotifyReportsForTheCurrentAddress_StillSuppresses_IgnoringCase()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var email = $"{Guid.NewGuid():N}@school.test";
        var subscriberId = await SeedSubscriberAsync(ctx, email);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] =
        [
            new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now, " " + email.ToUpperInvariant())
        ];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_PermanentFailure_SuppressesEveryRowSharingTheAddress()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        var onSend = await SeedSubscriberAsync(ctx, sharedEmail);
        var notOnSend = await SeedSubscriberAsync(ctx, sharedEmail);
        var (sendId, messageId) = await SeedSendAsync(ctx, onSend, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == onSend)).SuppressedAtUtc);
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == notOnSend)).SuppressedAtUtc);
        Assert.Equal(2, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Suppress"
              && (a.EntityId == onSend.ToString() || a.EntityId == notOnSend.ToString())));
    }

    [Fact]
    public async Task Reconcile_RowWithNoSubscriber_RecordsTheStatus_AndSuppressesNothing()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var messageId = Guid.NewGuid().ToString();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = now.AddHours(-1), RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = null,
            Status = "Sent", CreatedAtUtc = now.AddHours(-1), SentAtUtc = now.AddHours(-1),
            NotifyMessageId = messageId, Attempts = 1
        });
        await ctx.SaveChangesAsync();
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        // The shared audit table is append-only and never truncated between tests, so the
        // assertion below is a before/after delta rather than a blanket "no Suppress row exists" —
        // other tests in the same run legitimately write Suppress rows of their own.
        var suppressAuditsBefore = await ctx.AuditEntries.CountAsync(a => a.Action == "Suppress");

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, recipient.DeliveryStatus);
        var suppressAuditsAfter = await verify.AuditEntries.CountAsync(a => a.Action == "Suppress");
        Assert.Equal(suppressAuditsBefore, suppressAuditsAfter);
    }

    [Fact]
    public async Task Reconcile_RowWithNoSubscriber_TemporaryFailureRuleIsSkipped()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var messageId = Guid.NewGuid().ToString();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = now.AddHours(-1), RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = null,
            Status = "Sent", CreatedAtUtc = now.AddHours(-1), SentAtUtc = now.AddHours(-1),
            NotifyMessageId = messageId, Attempts = 1
        });
        await ctx.SaveChangesAsync();
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TemporaryFailure, now)];

        // Never throws evaluating a consecutive-failure rule against an address that does not
        // exist — the call simply records the status and returns.
        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.TemporaryFailure, recipient.DeliveryStatus);
    }

    // ── The derived consecutive-temporary-failure rule ──────────────────────

    [Fact]
    public async Task Reconcile_OneTemporaryFailure_DoesNotSuppress()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TemporaryFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_ThreeConsecutiveTemporaryFailuresAcrossThreeSends_Suppresses()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));

        var client = new RecordingStatusClient();
        client.Statuses[send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)];
        client.Statuses[send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.TemporaryFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using (var check = fixture.CreateContext())
        {
            Assert.Null((await check.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
        }

        // send3's lease from the first pass (which claimed it too, even though nothing was queued
        // for it yet) will not be due again at the same instant — advance past the ten-minute lease.
        var secondPass = now.AddMinutes(11);
        client.Statuses[send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, secondPass)];
        await Sut(ctx, client).ReconcileDueAsync(secondPass);

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == subscriberId);
        Assert.NotNull(subscriber.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.RepeatedTemporaryFailure, subscriber.SuppressionReason);
        _ = send1; _ = send2;
    }

    [Fact]
    public async Task Reconcile_DeliveredBetweenTemporaryFailures_BreaksTheRun()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-4));
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (send4, msg4) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));

        var client = new RecordingStatusClient
        {
            Statuses =
            {
                [send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.Delivered, now)],
                [send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send4.ToString()] = [new NotifyMessageStatus(msg4, NotifyDeliveryStatus.TemporaryFailure, now)]
            }
        };

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_ExaminesClaimedSendsOldestFirst_WhateverOrderTheRowsAreStoredIn()
    {
        // A pass examines the sends it claims oldest first, so a delivery that resolved between two
        // temporary failures is on record before the newer failure is evaluated. That order has to
        // come from the query, not from where rows happen to sit in the table. Two things a busy
        // table does on its own are reproduced here: rewriting send2's row stores it after send3
        // and send4, and a few hundred settled sends plus fresh statistics make the planner join
        // the claim by scanning the table rather than walking the claimed ids in order. Examined
        // in storage order, send4 would be evaluated against TF, TF, TF with send2 not yet
        // resolved, and the address would be suppressed although a delivery broke its run.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-4));
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (send4, msg4) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        await ctx.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE notification_sends SET subject = subject WHERE id = {send2}");

        for (var i = 0; i < 300; i++)
        {
            var settledId = Guid.NewGuid();
            _sendIds.Add(settledId);
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = settledId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
                CreatedAtUtc = now.AddDays(-1), RecipientCount = 0, DeliveryReconciledAtUtc = now
            });
        }
        await ctx.SaveChangesAsync();
        await ctx.Database.ExecuteSqlRawAsync("ANALYZE notification_sends");

        var client = new RecordingStatusClient
        {
            Statuses =
            {
                [send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.Delivered, now)],
                [send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send4.ToString()] = [new NotifyMessageStatus(msg4, NotifyDeliveryStatus.TemporaryFailure, now)]
            }
        };

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
        var mine = new[] { send1, send2, send3, send4 }.Select(id => id.ToString()).ToList();
        Assert.Equal(mine, client.Calls.Select(c => c.Reference).Where(mine.Contains).ToList());
    }

    // Simulates a second replica that has written (but not yet committed) a temporary-failure
    // resolution for send2 while this reconciler resolves send3 for the same address. Under plain
    // READ COMMITTED reads, an uncommitted write from another session is invisible regardless of any
    // lock, so the only way this reconciler can correctly count all three is by blocking until the
    // other transaction commits — which is exactly what the address-level lock is for.
    [Fact]
    public async Task Reconcile_AnotherReplicasUncommittedResolutionForTheSameAddress_IsWaitedForRatherThanMissed()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        _ = msg2;

        var setupClient = new RecordingStatusClient();
        setupClient.Statuses[send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)];
        await Sut(ctx, setupClient).ReconcileDueAsync(now);

        var send2RecipientId = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == send2).Select(r => r.Id).SingleAsync();

        // Keeps send2 out of this reconciler's claim — the "other replica" is handling it by hand.
        await ctx.NotificationSends.Where(s => s.Id == send2)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryNextCheckAtUtc, now.AddDays(1)));

        await using var otherReplicaConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await otherReplicaConnection.OpenAsync();
        await using var otherReplicaTx = await otherReplicaConnection.BeginTransactionAsync();
        var email = await ctx.Subscribers.Where(s => s.Id == subscriberId).Select(s => s.EmailNormalised).SingleAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtext(@email))", otherReplicaConnection, otherReplicaTx))
        {
            lockCommand.Parameters.AddWithValue("email", email);
            await lockCommand.ExecuteNonQueryAsync();
        }
        await using (var writeCommand = new Npgsql.NpgsqlCommand(
            "UPDATE notification_send_recipients SET delivery_status = 'temporary-failure', delivery_status_at_utc = now() WHERE id = @id",
            otherReplicaConnection, otherReplicaTx))
        {
            writeCommand.Parameters.AddWithValue("id", send2RecipientId);
            await writeCommand.ExecuteNonQueryAsync();
        }

        var pass2 = now.AddMinutes(11);
        var client = new RecordingStatusClient();
        client.Statuses[send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, pass2)];
        await using var ctxSut = fixture.CreateContext();
        var reconcileTask = Sut(ctxSut, client).ReconcileDueAsync(pass2);

        // Confirms the reconciler is genuinely blocked on this address's advisory lock before
        // releasing it, rather than assuming a fixed delay was long enough for it to have got
        // there — a regression that stopped it taking the lock at all would otherwise still pass.
        await WaitUntilWaitingOnAdvisoryLockAsync();
        await otherReplicaTx.CommitAsync();
        await reconcileTask;

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == subscriberId);
        Assert.NotNull(subscriber.SuppressedAtUtc);
        Assert.Equal(SuppressionReasons.RepeatedTemporaryFailure, subscriber.SuppressionReason);
    }

    [Fact]
    public async Task Reconcile_TemporaryFailuresResolvedOutOfOrder_StillSuppressOnTheThird()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (oldest, oldestMsg) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (middle, middleMsg) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (newest, newestMsg) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));

        var client = new RecordingStatusClient();

        // Pass 1: only the newest resolves. The lease bumps the other two forward, so each later
        // pass moves the clock past it rather than relying on the same instant.
        client.Statuses[newest.ToString()] = [new NotifyMessageStatus(newestMsg, NotifyDeliveryStatus.TemporaryFailure, now)];
        await Sut(ctx, client).ReconcileDueAsync(now);
        await using (var check1 = fixture.CreateContext())
        {
            Assert.Null((await check1.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
        }

        // Pass 2: the newest is already reconciled; the middle send resolves next.
        var pass2 = now.AddMinutes(11);
        client.Statuses[middle.ToString()] = [new NotifyMessageStatus(middleMsg, NotifyDeliveryStatus.TemporaryFailure, pass2)];
        await Sut(ctx, client).ReconcileDueAsync(pass2);
        await using (var check2 = fixture.CreateContext())
        {
            Assert.Null((await check2.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
        }

        // Pass 3: the oldest resolves last, completing the run.
        var pass3 = now.AddMinutes(22);
        client.Statuses[oldest.ToString()] = [new NotifyMessageStatus(oldestMsg, NotifyDeliveryStatus.TemporaryFailure, pass3)];
        await Sut(ctx, client).ReconcileDueAsync(pass3);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // ── Technical failure ───────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_TechnicalFailure_NeverSuppresses_AndRequeuesWhileAttemptsRemain()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1), attempts: 1);
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", recipient.Status);
        Assert.Null(recipient.NotifyMessageId);
        Assert.Null(recipient.DeliveryStatus);
        Assert.NotNull(recipient.NextAttemptAtUtc);
        Assert.True(recipient.NextAttemptAtUtc > now);

        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Null(send.CompletedAtUtc);

        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // A re-queue starts a fresh run of attempts, so an old time budget stamp does not carry over.
    [Fact]
    public async Task Reconcile_TechnicalFailure_RequeuesWithNoTimeBudgetStamp()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1), attempts: 1);
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.FirstFailedAtUtc, now.AddHours(-80)));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", recipient.Status);
        Assert.Null(recipient.FirstFailedAtUtc);
    }

    // The history of temporary failures is the history of the address each email went to. A
    // subscriber who moved from A to B carries no failures at A into B.
    [Fact]
    public async Task Reconcile_TemporaryFailuresAtAnOldAddress_DoNotCountTowardsTheNewAddress()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, _) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3));
        var (send2, _) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == send1 || r.NotificationSendId == send2)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.DeliveryStatus, NotifyDeliveryStatus.TemporaryFailure)
                .SetProperty(r => r.DeliveryStatusAtUtc, now));
        var newAddress = $"moved-{Guid.NewGuid():N}@school.test";
        await ctx.Subscribers.Where(s => s.Id == subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, newAddress));
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        var client = new RecordingStatusClient();
        client.Statuses[send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // Two Sent rows stored with an empty message id must not stop the rest of the send from being
    // reconciled.
    [Fact]
    public async Task Reconcile_TwoRowsWithAnEmptyMessageId_DoNotStopTheOthersBeingRecorded()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        for (var i = 0; i < 2; i++)
        {
            var other = await SeedSubscriberAsync(ctx);
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = other,
                Status = "Sent", CreatedAtUtc = now, SentAtUtc = now.AddHours(-1),
                NotifyMessageId = string.Empty, Attempts = 1
            });
        }
        await ctx.SaveChangesAsync();
        var client = new RecordingStatusClient();
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.NotifyMessageId == messageId);
        Assert.Equal(NotifyDeliveryStatus.Delivered, row.DeliveryStatus);
    }

    // Inserts a Sent row with no status just before the send is stamped reconciled, as a resend
    // landing between the earlier read and the stamp would.
    private sealed class LateSentRowInterceptor(Func<Task> insert) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _stamps;

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // The pass first stamps sends with nothing outstanding in one statement; the late row
            // lands before the per-send stamp that follows it.
            if (command.CommandText.Contains("SET delivery_reconciled_at_utc =", StringComparison.Ordinal)
                && ++_stamps == 2)
            {
                await insert();
            }
            return result;
        }
    }

    [Fact]
    public async Task Reconcile_ASentRowThatLandsBeforeTheFinalStamp_KeepsTheSendOpen()
    {
        var now = DateTime.UtcNow;
        await using var seed = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(seed);
        var (sendId, messageId) = await SeedSendAsync(seed, subscriberId, now.AddHours(-1));
        var client = new RecordingStatusClient();
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];
        var fired = false;
        var late = new LateSentRowInterceptor(async () =>
        {
            fired = true;
            await using var other = fixture.CreateContext();
            var lateSubscriber = await SeedSubscriberAsync(other);
            other.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = lateSubscriber,
                Status = "Sent", CreatedAtUtc = now, SentAtUtc = now, NotifyMessageId = "late-message", Attempts = 1
            });
            await other.SaveChangesAsync();
        });

        await using var ctx = fixture.CreateRetryingContext(late);
        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.True(fired, "The final stamp did not run.");
        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
    }

    [Fact]
    public async Task Reconcile_TechnicalFailureAtTheAttemptCeiling_IsTerminal()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1), attempts: 5);
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.TechnicalFailure, recipient.DeliveryStatus);
        Assert.Equal("Sent", recipient.Status);
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // The re-queue and the claim's attempt ceiling must use one value. The cases come from
    // NotificationOutbox.MaxAttempts, so a literal in the reconciler that differs from it fails here:
    // the last attempt below the ceiling must re-queue, and the attempt at the ceiling must not.
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public async Task Reconcile_TechnicalFailure_RequeuesExactlyBelowTheOutboxAttemptCeiling(
        int offsetFromCeiling, bool requeued)
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(
            ctx, subscriberId, now.AddHours(-1), attempts: NotificationOutbox.MaxAttempts + offsetFromCeiling);
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(requeued ? "Pending" : "Sent", recipient.Status);
        Assert.Equal(requeued ? null : NotifyDeliveryStatus.TechnicalFailure, recipient.DeliveryStatus);
    }

    [Fact]
    public async Task Reconcile_TechnicalFailures_AreNeutralInTheTemporaryFailureRun()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-4));
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3), attempts: 5);
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2));
        var (send4, msg4) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));

        var client = new RecordingStatusClient
        {
            Statuses =
            {
                [send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.TechnicalFailure, now)],
                [send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TemporaryFailure, now)],
                [send4.ToString()] = [new NotifyMessageStatus(msg4, NotifyDeliveryStatus.TemporaryFailure, now)]
            }
        };

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_ThreeTechnicalFailuresAlone_DoNotSuppress()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (send1, msg1) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-3), attempts: 5);
        var (send2, msg2) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-2), attempts: 5);
        var (send3, msg3) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1), attempts: 5);

        var client = new RecordingStatusClient
        {
            Statuses =
            {
                [send1.ToString()] = [new NotifyMessageStatus(msg1, NotifyDeliveryStatus.TechnicalFailure, now)],
                [send2.ToString()] = [new NotifyMessageStatus(msg2, NotifyDeliveryStatus.TechnicalFailure, now)],
                [send3.ToString()] = [new NotifyMessageStatus(msg3, NotifyDeliveryStatus.TechnicalFailure, now)]
            }
        };

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc);
    }

    // A cancel racing the re-queue: the send is cancelled on another connection after this
    // reconciler's claim but before it decides whether to re-queue. Reproduced with a row lock on
    // the send, taken after the claim (so it does not stop the claim itself) and held across the
    // window where the re-queue decision is made.
    [Fact]
    public async Task Reconcile_TechnicalFailure_WaitsForAConcurrentCancelRatherThanRequeuingPastIt()
    {
        // Forces the exact interleaving this guards against: the reconciler's ApplyAsync wins the
        // send row's lock first and re-queues the recipient to Pending, and only then does a real
        // NotificationOutbox.CancelAsync get the same lock. A raw connection takes that lock first
        // (after the claim, so it does not stop the claim itself) and holds it while both the
        // reconciler and the cancel queue up behind it in that order — confirmed by polling
        // pg_stat_activity for two genuinely blocked backends rather than assumed from a delay —
        // so releasing it deterministically lets the reconciler run to completion first, with the
        // cancel right behind it.
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient { Delay = TimeSpan.FromMilliseconds(300) };
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        // completed: false — a send that has not (yet) fully drained is the send a cancel can
        // actually act on: CancelAsync's own header stamp is conditional on the send not already
        // being finished, so a send that is genuinely done offers nothing for this race to prove.
        var (sendId, messageId) = await SeedSendAsync(
            ctx, subscriberId, now.AddHours(-1), attempts: 1, completed: false);
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        var reconcileTask = Sut(ctx, client).ReconcileDueAsync(now);

        // Gives the claim (fast, no delay) time to finish before this connection locks the same row
        // — otherwise the lock could make the claim itself skip the row via SKIP LOCKED.
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        await using var holdConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holdConnection.OpenAsync();
        await using var holdTx = await holdConnection.BeginTransactionAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT cancelled_at_utc FROM notification_sends WHERE id = @id FOR UPDATE",
            holdConnection, holdTx))
        {
            lockCommand.Parameters.AddWithValue("id", sendId);
            await using var reader = await lockCommand.ExecuteReaderAsync();
        }

        // The reconciler, still inside its delayed status fetch, has not reached ApplyAsync's own
        // lock attempt yet — wait for it to actually queue behind this hold before starting the
        // cancel, so the two are confirmed to queue in the intended order rather than assumed to.
        await WaitUntilWaitersReachAsync(1);

        await using var cancelCtx = fixture.CreateContext();
        var cancelTask = new NotificationOutbox(cancelCtx).CancelAsync(sendId, "admin");
        await WaitUntilWaitersReachAsync(2);

        await holdTx.CommitAsync();
        await reconcileTask;
        await cancelTask;

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        // Whichever of the two actually took the row lock second, the recipient must never be left
        // Pending on a cancelled send — the drain claim excludes cancelled sends, so a Pending row
        // there would never be picked up again.
        Assert.NotEqual("Pending", recipient.Status);
    }

    // Polls pg_stat_activity for at least the given number of backends genuinely blocked waiting
    // for a lock on notification_sends, rather than trusting a fixed delay to mean a task has
    // reached that point. Bounded so a real regression fails the test instead of hanging it.
    private async Task WaitUntilWaitersReachAsync(int expectedWaiters)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%notification_sends%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting >= expectedWaiters) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"Timed out waiting for {expectedWaiters} backend(s) blocked on notification_sends");
    }

    // As above, but for a backend genuinely blocked taking the temporary-failure address advisory
    // lock, rather than trusting a fixed delay to mean it has reached that point.
    private async Task WaitUntilWaitingOnAdvisoryLockAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%pg_advisory_xact_lock%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting >= 1) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail("Timed out waiting for a backend blocked on the address advisory lock");
    }

    [Fact]
    public async Task Reconcile_TechnicalFailureOnACancelledSend_IsTerminalNotRequeued()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(
            ctx, subscriberId, now.AddHours(-1), attempts: 1, cancelledAtUtc: now.AddMinutes(-30));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.TechnicalFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.TechnicalFailure, recipient.DeliveryStatus);
        Assert.Equal("Sent", recipient.Status);
        Assert.NotNull(recipient.NotifyMessageId);
    }

    // EnableRetryOnFailure re-runs the whole ApplyAsync delegate on a transient fault. A prior
    // attempt's AuditEntry object stays tracked as Added (it was never persisted), and without
    // clearing the tracker first, a retry's own Add would save a second copy alongside it.
    // Reproduced by tracking a stale entry by hand rather than forcing a real transient Postgres
    // fault, which the same ChangeTracker.Clear() at the top of the delegate must discard.
    [Fact]
    public async Task Reconcile_WithAStaleTrackedAuditEntryFromAnEarlierAttempt_DoesNotSaveItAlongsideTheRealOne()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        ctx.AuditEntries.Add(new AuditEntry
        {
            EntityType = "Subscriber", EntityId = subscriberId.ToString(), Action = "Suppress",
            NewValues = "{}", Timestamp = now, UserId = "stale-attempt"
        });

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Suppress" && a.EntityId == subscriberId.ToString()));
    }

    // ── Retention ────────────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_SendOlderThanRetention_MarksUnknownAndMakesNoApiCall()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddDays(-8));
        // Seeded but must never be asked for: the send is past retention before it is ever claimed.
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(0, client.Calls.Count(c => c.Reference == sendId.ToString()));
        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.UnknownAfterRetention, recipient.DeliveryStatus);
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);

        client.Calls.Clear();
        await Sut(ctx, client).ReconcileDueAsync(now.AddHours(1));
        Assert.Equal(0, client.Calls.Count(c => c.Reference == sendId.ToString()));
    }

    // The expiry sweep locks a send's rows in scan order, so a sign-in merge can deadlock with it.
    // PostgreSQL ends one side with 40P01, and the sweep must then run again.
    [Fact]
    public async Task Reconcile_ExpirySweep_RunsAgainAfterADeadlock()
    {
        var now = DateTime.UtcNow;
        await using var seed = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(seed);
        var (sendId, _) = await SeedSendAsync(seed, subscriberId, now.AddDays(-8));
        // The sweep's first statement is the first command of the pass that sets delivery_status.
        var deadlock = new FailFirstCommandInterceptor(
            "SET delivery_status =", Npgsql.PostgresErrorCodes.DeadlockDetected);

        await using var ctx = fixture.CreateRetryingContext(deadlock);
        await Sut(ctx, new RecordingStatusClient()).ReconcileDueAsync(now);

        Assert.True(deadlock.Matches > 1, "The statement that met the deadlock did not run again.");
        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.UnknownAfterRetention, recipient.DeliveryStatus);
    }

    // ── Scheduling ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_TransientStatus_IsNotWritten_AndTheSendStaysDue()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, "sending", null)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using (var verify = fixture.CreateContext())
        {
            var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
            Assert.Null(recipient.DeliveryStatus);
            var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
            Assert.Null(send.DeliveryReconciledAtUtc);
            Assert.Equal(now.AddMinutes(10), send.DeliveryNextCheckAtUtc!.Value, TimeSpan.FromSeconds(1));
        }

        client.Calls.Clear();
        await Sut(ctx, client).ReconcileDueAsync(now.AddMinutes(5));
        Assert.Empty(client.Calls);

        await Sut(ctx, client).ReconcileDueAsync(now.AddMinutes(11));
        Assert.NotEmpty(client.Calls);
    }

    [Fact]
    public async Task Reconcile_SendStillDraining_IsNotFinalised()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        await AddPendingRecipientAsync(ctx, sendId);
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
    }

    [Fact]
    public async Task Reconcile_HeldSendWithNothingLive_PushesTheNextCheckWellPastTheOrdinaryLease()
    {
        // A fully held send — nothing has even gone out yet, so there is nothing Sent to ask
        // Notify about — must not be reclaimed on every pass for as long as it stays held. That is
        // DB work with no Notify call behind it, competing for the fixed per-pass claim ceiling
        // against sends that do have something to check.
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Held send",
            CreatedAtUtc = now.AddHours(-1), RecipientCount = 1
        });
        var subscriberId = await SeedSubscriberAsync(ctx);
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Pending", CreatedAtUtc = now.AddHours(-1)
        });
        await ctx.SaveChangesAsync();

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Empty(client.Calls);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.Null(send.DeliveryReconciledAtUtc);
        // The ordinary claim lease is 10 minutes and the job runs every 15; anything past that
        // proves this was pushed out deliberately rather than left at the lease's own value.
        Assert.True(
            send.DeliveryNextCheckAtUtc > now.AddMinutes(15),
            $"Expected DeliveryNextCheckAtUtc well past {now.AddMinutes(15):O}, was {send.DeliveryNextCheckAtUtc:O}.");
    }

    [Fact]
    public async Task Reconcile_ANeverCheckedSend_IsClaimedAheadOfOlderSendsAlreadyCheckedBefore()
    {
        // The claim takes sends that have never been checked first, then those whose next check
        // fell due longest ago, and only then breaks ties by age. A full pass's worth of old sends
        // that keep coming back due (held sends, or ones Notify has nothing on yet) therefore
        // cannot keep a newly drained send out of every pass just by being older.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var recheckIds = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            var (sendId, _) = await SeedSendAsync(ctx, subscriberId, now.AddDays(-2).AddMinutes(i));
            recheckIds.Add(sendId);
        }
        await ctx.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE notification_sends SET delivery_next_check_at_utc = {now.AddMinutes(-5)} WHERE id = ANY({recheckIds.ToArray()})");
        var (freshSend, freshMsg) = await SeedSendAsync(ctx, await SeedSubscriberAsync(ctx), now.AddMinutes(-30));

        var client = new RecordingStatusClient
        {
            Statuses =
            {
                [freshSend.ToString()] = [new NotifyMessageStatus(freshMsg, NotifyDeliveryStatus.Delivered, now)]
            }
        };

        await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Contains(client.Calls, c => c.Reference == freshSend.ToString());
    }

    // A send held for longer than the finalise window (sending off, or no usable key) must not be
    // finalised while it's still draining — created_at_utc alone is not evidence the send is done,
    // only that nobody has sent it yet. Finalising here would stop this send ever being claimed
    // again (the claim query requires delivery_reconciled_at_utc IS NULL), so once sending resumes
    // and the held row is actually sent, its delivery status would never be polled.
    [Fact]
    public async Task Reconcile_SendHeldPastTheFinaliseWindow_IsNotFinalised_AndIsStillPolledOnceItsHeldRowIsSent()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        // Created 9 days ago — past the 8-day finalise window — but one recipient is still
        // Pending, exactly as a send held by "sending off" or "no usable key" would be.
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddDays(-9));
        var pendingRecipientId = Guid.NewGuid();
        var pendingSubscriberId = await SeedSubscriberAsync(ctx);
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = pendingRecipientId, NotificationSendId = sendId, SubscriberId = pendingSubscriberId,
            Status = "Pending", CreatedAtUtc = now.AddDays(-9)
        });
        await ctx.SaveChangesAsync();
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using (var verify = fixture.CreateContext())
        {
            Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
        }

        // Sending resumes and the held row drains.
        var newMessageId = Guid.NewGuid().ToString();
        await using (var updateCtx = fixture.CreateContext())
        {
            await updateCtx.NotificationSendRecipients.Where(r => r.Id == pendingRecipientId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Sent")
                    .SetProperty(r => r.SentAtUtc, now)
                    .SetProperty(r => r.NotifyMessageId, newMessageId));
        }
        client.Statuses[sendId.ToString()] =
        [
            new NotifyMessageStatus(messageId, NotifyDeliveryStatus.Delivered, now),
            new NotifyMessageStatus(newMessageId, NotifyDeliveryStatus.Delivered, now)
        ];
        client.Calls.Clear();

        // A fresh context: the first ctx's change tracker still holds the recipient it seeded
        // with its original Status, which a raw-SQL update through a different context (as
        // sending-resumes-and-drains would be, from another process entirely) never invalidates.
        // Past the first pass's own next-check time too, so the send is due again — pushed out an
        // hour rather than the ordinary 10-minute lease, because that first pass had nothing live
        // to ask Notify about at all (the one Sent row was already past its retention window).
        await using var secondPassCtx = fixture.CreateContext();
        await Sut(secondPassCtx, client).ReconcileDueAsync(now.AddHours(1).AddMinutes(1));

        // Proves the send was actually claimed and polled on this second pass — it would not
        // have been if the first pass had wrongly finalised it while the row was still Pending.
        Assert.Contains(client.Calls, c => c.Reference == sendId.ToString());
        await using var finalVerify = fixture.CreateContext();
        var drainedRecipient = await finalVerify.NotificationSendRecipients.SingleAsync(r => r.Id == pendingRecipientId);
        Assert.Equal(NotifyDeliveryStatus.Delivered, drainedRecipient.DeliveryStatus);
        Assert.NotNull((await finalVerify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
    }

    // ── Safe under concurrency ──────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_RunTwiceConcurrently_WritesOnceAndAuditsOnce()
    {
        var now = DateTime.UtcNow;
        await using var seedCtx = fixture.CreateContext();
        var (sendId, recipients) = await SeedBulkSendAsync(seedCtx, 300, now.AddHours(-1));
        var permFailRecipient = recipients[0];

        var statuses = recipients
            .Select((r, i) => new NotifyMessageStatus(
                r.MessageId, i == 0 ? NotifyDeliveryStatus.PermanentFailure : NotifyDeliveryStatus.Delivered, now))
            .ToList();

        var clientA = new RecordingStatusClient { Delay = TimeSpan.FromMilliseconds(300) };
        var clientB = new RecordingStatusClient { Delay = TimeSpan.FromMilliseconds(300) };
        clientA.Statuses[sendId.ToString()] = statuses;
        clientB.Statuses[sendId.ToString()] = statuses;

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        var reconcilerA = Sut(ctxA, clientA);
        var reconcilerB = Sut(ctxB, clientB);

        await Task.WhenAll(reconcilerA.ReconcileDueAsync(now), reconcilerB.ReconcileDueAsync(now));

        // The lease means only one replica's claim actually holds the send — the other examines
        // nothing and makes no calls for it.
        var totalCalls = clientA.Calls.Count(c => c.Reference == sendId.ToString())
                        + clientB.Calls.Count(c => c.Reference == sendId.ToString());
        Assert.Equal(2, totalCalls); // 300 recipients: ceil(300 / 250) = 2 calls, made once.

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Suppress"
              && a.EntityId == permFailRecipient.SubscriberId.ToString()));
        Assert.NotNull((await verify.Subscribers.SingleAsync(s => s.Id == permFailRecipient.SubscriberId)).SuppressedAtUtc);
    }

    [Fact]
    public async Task Reconcile_OverlappingPassesAfterLeaseExpiry_DoNotDoubleSuppress()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        var (sendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[sendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        DateTime firstSuppressedAtUtc;
        await using (var check = fixture.CreateContext())
        {
            firstSuppressedAtUtc = (await check.Subscribers.SingleAsync(s => s.Id == subscriberId)).SuppressedAtUtc!.Value;
        }

        // Simulate a lease that expired mid-pass and got picked back up.
        await using (var reset = fixture.CreateContext())
        {
            await reset.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.DeliveryNextCheckAtUtc, now)
                    .SetProperty(s => s.DeliveryReconciledAtUtc, (DateTime?)null));
        }

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.Id == subscriberId);
        Assert.Equal(firstSuppressedAtUtc, subscriber.SuppressedAtUtc);
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Suppress" && a.EntityId == subscriberId.ToString()));
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, recipient.DeliveryStatus);
    }

    // ── Resilience ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_NotifyErrorOnOneSend_DoesNotStopTheOthers()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberA = await SeedSubscriberAsync(ctx);
        var subscriberB = await SeedSubscriberAsync(ctx);
        var (sendA, msgA) = await SeedSendAsync(ctx, subscriberA, now.AddHours(-1));
        var (sendB, msgB) = await SeedSendAsync(ctx, subscriberB, now.AddHours(-1));

        client.ThrowFor(sendA.ToString(), new HttpRequestException("simulated Notify outage"));
        client.Statuses[sendB.ToString()] = [new NotifyMessageStatus(msgB, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        // Asserted per send rather than via summary.SendsExamined: a due send left over from another
        // test class sharing this database would inflate that count without this test's own sends
        // being any less correct.
        await using var verify = fixture.CreateContext();
        Assert.Equal(
            NotifyDeliveryStatus.Delivered,
            (await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendB)).DeliveryStatus);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendA)).DeliveryReconciledAtUtc);
        _ = msgA;
    }

    // A send whose status client throws something other than a Notify or transport error (a DB
    // exception mid-write, for example) must not abort the pass for every other claimed send.
    [Fact]
    public async Task Reconcile_UnexpectedExceptionOnOneSend_DoesNotStopTheOthers()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberA = await SeedSubscriberAsync(ctx);
        var subscriberB = await SeedSubscriberAsync(ctx);
        var (sendA, msgA) = await SeedSendAsync(ctx, subscriberA, now.AddHours(-1));
        var (sendB, msgB) = await SeedSendAsync(ctx, subscriberB, now.AddHours(-1));

        client.ThrowFor(sendA.ToString(), new InvalidOperationException("simulated unexpected failure"));
        client.Statuses[sendB.ToString()] = [new NotifyMessageStatus(msgB, NotifyDeliveryStatus.Delivered, now)];

        await Sut(ctx, client).ReconcileDueAsync(now);

        await using var verify = fixture.CreateContext();
        Assert.Equal(
            NotifyDeliveryStatus.Delivered,
            (await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendB)).DeliveryStatus);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendA)).DeliveryReconciledAtUtc);
        _ = msgA;
    }

    // ── End to end ───────────────────────────────────────────────────────

    [Fact]
    public async Task Reconcile_ThenNextSend_ExcludesTheSuppressedSubscriberFromTheNextEnqueue()
    {
        var now = DateTime.UtcNow;
        var client = new RecordingStatusClient();
        await using var ctx = fixture.CreateContext();
        var subscriberId = await SeedSubscriberAsync(ctx);
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var (firstSendId, messageId) = await SeedSendAsync(ctx, subscriberId, now.AddHours(-1));
        client.Statuses[firstSendId.ToString()] = [new NotifyMessageStatus(messageId, NotifyDeliveryStatus.PermanentFailure, now)];
        await Sut(ctx, client).ReconcileDueAsync(now);

        // A new send is queued for the same page after the address has been suppressed.
        await using var enqueueCtx = fixture.CreateContext();
        var secondSendId = await new NotificationOutbox(enqueueCtx)
            .EnqueuePageChangeAsync(_pageId, "Page updated again", null, "editor", null);

        // The suppressed subscriber must get no row on the new send at all — enqueue already
        // excludes them.
        Assert.False(await enqueueCtx.NotificationSendRecipients.AnyAsync(
            r => r.NotificationSendId == secondSendId && r.SubscriberId == subscriberId));
    }
}
