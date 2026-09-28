using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// RoutingNotifyDeliveryStatusClient's own decision — real, fake, or unavailable — made from a
/// send's own rows rather than the mode in effect right now, because the two can disagree once a
/// key is added or removed mid-send on a UseFake host.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DeliveryStatusRoutingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"routing-status-{slug}", Title = "Routing status page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedSendAsync(
        PortalDbContext ctx, IReadOnlyList<(string email, bool mocked)> recipients)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = recipients.Count
        });

        foreach (var (email, mocked) in recipients)
        {
            var subscriberId = Guid.NewGuid();
            _subscriberIds.Add(subscriberId);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = email,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = "Sent", CreatedAtUtc = DateTime.UtcNow, SentAtUtc = DateTime.UtcNow,
                NotifyMessageId = Guid.NewGuid().ToString(), Mocked = mocked
            });
        }

        await ctx.SaveChangesAsync();
        return sendId;
    }

    private static (RoutingNotifyDeliveryStatusClient Sut, INotifyDeliveryStatusClient RealClient) Sut(
        PortalDbContext ctx, bool keyAvailable)
    {
        var runtime = Substitute.For<INotifyRuntime>();
        var realStatusClient = Substitute.For<INotifyDeliveryStatusClient>();
        realStatusClient
            .GetEmailStatusesByReferenceAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage([new NotifyMessageStatus("real-notify-id", "delivered", DateTime.UtcNow)], false));

        var channel = keyAvailable
            ? new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), realStatusClient, IsMocked: false, MockReason: null,
                TemplateId: null, ReplyToId: null)
            : new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), null, IsMocked: true, MockReason: NotifyMockReason.NoKey,
                TemplateId: null, ReplyToId: null);

        runtime.GetChannelAsync(NotifyChannelPurpose.Status, Arg.Any<CancellationToken>()).Returns(channel);

        var fake = new FakeNotifyDeliveryStatusClient(ctx);
        return (new RoutingNotifyDeliveryStatusClient(runtime, fake, ctx), realStatusClient);
    }

    [Fact]
    public async Task AllMockedSend_IsResolvedByTheSimulator()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, [("perm-fail@simulator.notify", true)]);
        var (sut, real) = Sut(ctx, keyAvailable: true);

        var page = await sut.GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Single(page.Messages);
        Assert.Equal("permanent-failure", page.Messages[0].Status);
        await real.DidNotReceiveWithAnyArgs().GetEmailStatusesByReferenceAsync(default!, default, default);
    }

    [Fact]
    public async Task RealSend_IsPolledThroughTheRealClient()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, [("real@school.test", false)]);
        var (sut, real) = Sut(ctx, keyAvailable: true);

        var page = await sut.GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Single(page.Messages);
        Assert.Equal("real-notify-id", page.Messages[0].Id);
        await real.Received(1).GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RealSendWithNoKey_ThrowsUnavailable_StaysDue()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, [("real@school.test", false)]);
        var (sut, _) = Sut(ctx, keyAvailable: false);

        await Assert.ThrowsAsync<NotifyStatusUnavailableException>(
            () => sut.GetEmailStatusesByReferenceAsync(sendId.ToString(), null));
    }

    [Fact]
    public async Task MixedSend_RoutesToTheRealClient()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx,
        [
            ("real@school.test", false),
            ("perm-fail@simulator.notify", true)
        ]);
        var (sut, real) = Sut(ctx, keyAvailable: true);

        await sut.GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        await real.Received(1).GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Simulator_IgnoresNonMockedRows()
    {
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, [("real@school.test", false)]);
        var fake = new FakeNotifyDeliveryStatusClient(ctx);

        var page = await fake.GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Empty(page.Messages);
    }
}
