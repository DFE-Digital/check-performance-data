using System.Collections.Concurrent;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The reconciler also records what Notify said on the email log: for page-change emails from the
/// by-reference page loop, and for every other email from a bounded look-up by message id.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DeliveryStatusEmailLogTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _sendIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _logIds = [];
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    public async Task InitializeAsync()
    {
        _currentUser.UserId.Returns("rules-engine-worker");
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"elog-{slug}", Title = "Email log page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => _logIds.Contains(e.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private DeliveryStatusReconciler Sut(PortalDbContext ctx, INotifyDeliveryStatusClient client) =>
        new(ctx, client, _currentUser, NullLogger<DeliveryStatusReconciler>.Instance);

    private async Task<Guid> SeedLogAsync(
        string? messageId, string? clientReference, DateTime createdAtUtc,
        string outcome = "Sent", string? deliveryStatus = null, Guid? resendOfId = null)
    {
        await using var ctx = fixture.CreateContext();
        var id = Guid.NewGuid();
        _logIds.Add(id);
        ctx.EmailLogEntries.Add(new EmailLogEntry
        {
            Id = id, CreatedAtUtc = createdAtUtc, Source = "Module", TemplateKey = "Generic",
            Recipient = $"{id:N}@school.test", Subject = "Subject", Outcome = outcome,
            NotifyMessageId = messageId, ClientReference = clientReference,
            DeliveryStatus = deliveryStatus,
            DeliveryStatusAtUtc = deliveryStatus is null ? null : createdAtUtc,
            ResendOfId = resendOfId
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<EmailLogEntry> LoadAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.EmailLogEntries.AsNoTracking().SingleAsync(e => e.Id == id);
    }

    // One send with one sent recipient; returns the send id and that recipient's message id.
    private async Task<(Guid SendId, string MessageId)> SeedSendAsync(DateTime sentAtUtc)
    {
        await using var ctx = fixture.CreateContext();
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var messageId = Guid.NewGuid().ToString();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = sentAtUtc, RecipientCount = 1, CompletedAtUtc = sentAtUtc
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Sent", CreatedAtUtc = sentAtUtc, SentAtUtc = sentAtUtc,
            NotifyMessageId = messageId, Attempts = 1
        });
        await ctx.SaveChangesAsync();
        return (sendId, messageId);
    }

    private sealed class StatusClient : INotifyDeliveryStatusClient
    {
        public readonly Dictionary<string, List<NotifyMessageStatus>> ByReference = new();
        public readonly Dictionary<string, NotifyMessageStatus> ById = new();
        public readonly HashSet<string> ThrowForId = [];
        public readonly ConcurrentQueue<string> ByIdCalls = new();

        public Task<NotifyStatusPage> GetEmailStatusesByReferenceAsync(
            string reference, string? olderThanId, CancellationToken cancellationToken = default) =>
            Task.FromResult(olderThanId is null && ByReference.TryGetValue(reference, out var all)
                ? new NotifyStatusPage(all, false)
                : new NotifyStatusPage([], false));

        public Task<NotifyMessageStatus?> GetEmailStatusByIdAsync(
            string notifyId, CancellationToken cancellationToken = default)
        {
            ByIdCalls.Enqueue(notifyId);
            if (ThrowForId.Contains(notifyId)) throw new InvalidOperationException("Notify is down.");
            return Task.FromResult(ById.GetValueOrDefault(notifyId));
        }
    }

    // ── Page-change emails: mirrored from the by-reference page loop ───────────

    [Fact]
    public async Task PageChangeLogRows_GetTheStatusOfEveryTerminalMessageNotifyReturns()
    {
        var now = DateTime.UtcNow;
        var (sendId, outstandingId) = await SeedSendAsync(now.AddHours(-1));
        // A message the recipient row no longer points at, for example an earlier attempt.
        var earlierId = Guid.NewGuid().ToString();
        var stillSendingId = Guid.NewGuid().ToString();
        var outstandingLog = await SeedLogAsync(outstandingId, sendId.ToString(), now.AddHours(-1));
        var earlierLog = await SeedLogAsync(earlierId, sendId.ToString(), now.AddHours(-2));
        var sendingLog = await SeedLogAsync(stillSendingId, sendId.ToString(), now.AddHours(-2));
        var client = new StatusClient();
        client.ByReference[sendId.ToString()] =
        [
            new(outstandingId, NotifyDeliveryStatus.Delivered, now),
            new(earlierId, NotifyDeliveryStatus.PermanentFailure, now),
            new(stillSendingId, "sending", null)
        ];

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.Delivered, (await LoadAsync(outstandingLog)).DeliveryStatus);
        var earlier = await LoadAsync(earlierLog);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, earlier.DeliveryStatus);
        Assert.NotNull(earlier.DeliveryStatusAtUtc);
        Assert.Null((await LoadAsync(sendingLog)).DeliveryStatus);
    }

    [Fact]
    public async Task PageChangeLogRows_AreWrittenOnce()
    {
        var now = DateTime.UtcNow;
        var (sendId, messageId) = await SeedSendAsync(now.AddHours(-1));
        var logId = await SeedLogAsync(messageId, sendId.ToString(), now.AddHours(-1),
            deliveryStatus: NotifyDeliveryStatus.Delivered);
        var before = (await LoadAsync(logId)).DeliveryStatusAtUtc;
        var client = new StatusClient();
        client.ByReference[sendId.ToString()] = [new(messageId, NotifyDeliveryStatus.PermanentFailure, now)];

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        var after = await LoadAsync(logId);
        Assert.Equal(NotifyDeliveryStatus.Delivered, after.DeliveryStatus);
        Assert.Equal(before, after.DeliveryStatusAtUtc);
    }

    [Fact]
    public async Task PageChangeLogRows_PastRetention_BecomeUnknown()
    {
        var now = DateTime.UtcNow;
        var (sendId, messageId) = await SeedSendAsync(now.AddDays(-10));
        var logId = await SeedLogAsync(messageId, sendId.ToString(), now.AddDays(-10));
        var recentLog = await SeedLogAsync(Guid.NewGuid().ToString(), sendId.ToString(), now.AddDays(-1));

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, new StatusClient()).ReconcileDueAsync(now);

        var expired = await LoadAsync(logId);
        Assert.Equal(NotifyDeliveryStatus.UnknownAfterRetention, expired.DeliveryStatus);
        Assert.NotNull(expired.DeliveryStatusAtUtc);
        Assert.Null((await LoadAsync(recentLog)).DeliveryStatus);
    }

    // ── Every other email: the by-id pass ──────────────────────────────────────

    [Fact]
    public async Task ByIdPass_RecordsTerminalStatuses_AndLeavesTheRestAlone()
    {
        var now = DateTime.UtcNow;
        var delivered = Guid.NewGuid().ToString();
        var technical = Guid.NewGuid().ToString();
        var sending = Guid.NewGuid().ToString();
        var unknownToNotify = Guid.NewGuid().ToString();
        var notSent = Guid.NewGuid().ToString();
        var sendRef = Guid.NewGuid().ToString();
        var deliveredLog = await SeedLogAsync(delivered, "list-signup-confirmation", now.AddHours(-3));
        var technicalLog = await SeedLogAsync(technical, null, now.AddHours(-3));
        var sendingLog = await SeedLogAsync(sending, null, now.AddHours(-3));
        var unknownLog = await SeedLogAsync(unknownToNotify, null, now.AddHours(-3));
        var notSentLog = await SeedLogAsync(notSent, null, now.AddHours(-3), outcome: "NotSent");
        var sendRefLog = await SeedLogAsync(sendRef, Guid.NewGuid().ToString(), now.AddHours(-3));
        var client = new StatusClient();
        client.ById[delivered] = new(delivered, NotifyDeliveryStatus.Delivered, now);
        client.ById[technical] = new(technical, NotifyDeliveryStatus.TechnicalFailure, now);
        client.ById[sending] = new(sending, "sending", null);
        client.ById[notSent] = new(notSent, NotifyDeliveryStatus.Delivered, now);
        client.ById[sendRef] = new(sendRef, NotifyDeliveryStatus.Delivered, now);

        ReconcileSummary summary;
        await using (var ctx = fixture.CreateContext()) summary = await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.Delivered, (await LoadAsync(deliveredLog)).DeliveryStatus);
        Assert.Equal(NotifyDeliveryStatus.TechnicalFailure, (await LoadAsync(technicalLog)).DeliveryStatus);
        Assert.Null((await LoadAsync(sendingLog)).DeliveryStatus);
        Assert.Equal(NotifyDeliveryStatus.UnknownAfterRetention, (await LoadAsync(unknownLog)).DeliveryStatus);
        Assert.Null((await LoadAsync(notSentLog)).DeliveryStatus);
        Assert.Null((await LoadAsync(sendRefLog)).DeliveryStatus);
        Assert.DoesNotContain(notSent, client.ByIdCalls);
        Assert.DoesNotContain(sendRef, client.ByIdCalls);
        Assert.True(summary.EmailLogRecorded >= 2);
    }

    // A resend from the email log keeps its send's id as the reference. The send can be finished
    // with before the resend goes, so the resend is looked up by id.
    [Fact]
    public async Task ByIdPass_LooksUpAResendThatCarriesASendId()
    {
        var now = DateTime.UtcNow;
        var (sendId, _) = await SeedSendAsync(now.AddHours(-2));
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryReconciledAtUtc, now.AddHours(-1)));
        }
        var original = await SeedLogAsync(Guid.NewGuid().ToString(), sendId.ToString(), now.AddHours(-2));
        var resent = Guid.NewGuid().ToString();
        var resendLog = await SeedLogAsync(resent, sendId.ToString(), now.AddMinutes(-30), resendOfId: original);
        var client = new StatusClient();
        client.ById[resent] = new(resent, NotifyDeliveryStatus.PermanentFailure, now);

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Contains(resent, client.ByIdCalls);
        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, (await LoadAsync(resendLog)).DeliveryStatus);
    }

    // A row Notify is still sending gets its next look only after the lease, so rows that stay
    // unresolved cannot hold the head of the queue and keep newer rows waiting. Each row is asked
    // about once per lease, even across two passes at once.
    [Fact]
    public async Task ByIdPass_RowsStillBeingSent_DoNotBlockNewerRows()
    {
        var now = DateTime.UtcNow;
        var client = new StatusClient();
        var inFlight = new List<string>();
        for (var i = 0; i < 55; i++)
        {
            var id = Guid.NewGuid().ToString();
            inFlight.Add(id);
            await SeedLogAsync(id, null, now.AddDays(-3).AddSeconds(i));
            client.ById[id] = new(id, "sending", null);
        }
        var newer = Guid.NewGuid().ToString();
        var newerLog = await SeedLogAsync(newer, null, now.AddHours(-1));
        client.ById[newer] = new(newer, NotifyDeliveryStatus.Delivered, now);

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);
        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.Delivered, (await LoadAsync(newerLog)).DeliveryStatus);
        Assert.All(inFlight, id => Assert.Single(client.ByIdCalls, c => c == id));
    }

    [Fact]
    public async Task ByIdPass_NeverSuppressesOrRequeues()
    {
        var now = DateTime.UtcNow;
        var messageId = Guid.NewGuid().ToString();
        var logId = await SeedLogAsync(messageId, null, now.AddHours(-1));
        var client = new StatusClient();
        client.ById[messageId] = new(messageId, NotifyDeliveryStatus.PermanentFailure, now);
        long auditBefore;
        await using (var ctx = fixture.CreateContext()) auditBefore = await ctx.AuditEntries.LongCountAsync();

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.PermanentFailure, (await LoadAsync(logId)).DeliveryStatus);
        await using var verify = fixture.CreateContext();
        Assert.Equal(auditBefore, await verify.AuditEntries.LongCountAsync());
    }

    [Fact]
    public async Task ByIdPass_PastRetention_BecomesUnknown_WithoutAskingNotify()
    {
        var now = DateTime.UtcNow;
        var messageId = Guid.NewGuid().ToString();
        var logId = await SeedLogAsync(messageId, "template-test-send", now.AddDays(-9));
        var client = new StatusClient();

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.UnknownAfterRetention, (await LoadAsync(logId)).DeliveryStatus);
        Assert.DoesNotContain(messageId, client.ByIdCalls);
    }

    [Fact]
    public async Task ByIdPass_AsksNotifyAboutAtMostFiftyRowsPerRun()
    {
        var now = DateTime.UtcNow;
        var client = new StatusClient();
        for (var i = 0; i < 60; i++)
        {
            var id = Guid.NewGuid().ToString();
            await SeedLogAsync(id, null, now.AddHours(-1).AddSeconds(i));
            client.ById[id] = new(id, NotifyDeliveryStatus.Delivered, now);
        }

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(50, client.ByIdCalls.Count);
    }

    [Fact]
    public async Task ByIdPass_ALookupThatFails_DoesNotStopTheRun()
    {
        var now = DateTime.UtcNow;
        var failing = Guid.NewGuid().ToString();
        var fine = Guid.NewGuid().ToString();
        await SeedLogAsync(failing, null, now.AddHours(-5));
        var fineLog = await SeedLogAsync(fine, null, now.AddHours(-4));
        var client = new StatusClient();
        client.ThrowForId.Add(failing);
        client.ById[fine] = new(fine, NotifyDeliveryStatus.Delivered, now);

        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.Equal(NotifyDeliveryStatus.Delivered, (await LoadAsync(fineLog)).DeliveryStatus);
    }

    [Fact]
    public async Task ByIdPass_AMessageNotifyHasNoRecordOf_IsResolved_AndNoLongerBlocksNewerRows()
    {
        var now = DateTime.UtcNow;
        var notFoundLogs = new List<Guid>();
        for (var i = 0; i < 55; i++)
        {
            notFoundLogs.Add(await SeedLogAsync(Guid.NewGuid().ToString(), null, now.AddDays(-3).AddSeconds(i)));
        }
        var newer = Guid.NewGuid().ToString();
        var newerLog = await SeedLogAsync(newer, null, now.AddHours(-1));
        var client = new StatusClient();
        client.ById[newer] = new(newer, NotifyDeliveryStatus.Delivered, now);

        // The first run gives the not-found rows their answer; the second reaches the newer row.
        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);
        await using (var ctx = fixture.CreateContext()) await Sut(ctx, client).ReconcileDueAsync(now);

        Assert.All(notFoundLogs, id => Assert.Equal(
            NotifyDeliveryStatus.UnknownAfterRetention, LoadAsync(id).Result.DeliveryStatus));
        Assert.Equal(NotifyDeliveryStatus.Delivered, (await LoadAsync(newerLog)).DeliveryStatus);
    }
}
