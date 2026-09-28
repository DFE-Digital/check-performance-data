using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The local stand-in for GOV.UK Notify's delivery-status API. Pins the properties the real
/// reconciler depends on: the two simulator addresses, newest-first paging with no gaps or overlap,
/// and refusing anything that is not a send id.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class FakeNotifyDeliveryStatusClientTests(PostgresFixture fixture) : IAsyncLifetime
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
            Id = _pageId, Segment = slug, Path = $"fake-status-{slug}", Title = "Fake status page",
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

    private FakeNotifyDeliveryStatusClient Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task<Guid> SeedSendAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        IReadOnlyList<(string email, DateTime sentAtUtc, bool hasMessageId)> recipients)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Subject",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = recipients.Count
        });

        foreach (var (email, sentAtUtc, hasMessageId) in recipients)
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
                Status = "Sent", CreatedAtUtc = DateTime.UtcNow, SentAtUtc = sentAtUtc,
                NotifyMessageId = hasMessageId ? Guid.NewGuid().ToString() : null,
                // This client now only reports mocked rows (see RoutingNotifyDeliveryStatusClient,
                // which is what actually decides real vs. fake for a genuinely mixed send).
                Mocked = true
            });
        }

        await ctx.SaveChangesAsync();
        return sendId;
    }

    [Fact]
    public async Task ReturnsSimulatorStatusesByAddress()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx,
        [
            ("perm-fail@simulator.notify", now, true),
            ("temp-fail@simulator.notify", now, true),
            ("technical-fail@simulator.notify", now, true),
            ("head@school.test", now, true)
        ]);

        var page = await Sut(ctx).GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Equal(4, page.Messages.Count);
        var byStatus = page.Messages.GroupBy(m => m.Status).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byStatus["permanent-failure"]);
        Assert.Equal(1, byStatus["temporary-failure"]);
        Assert.Equal(1, byStatus["technical-failure"]);
        Assert.Equal(1, byStatus["delivered"]);
        Assert.All(page.Messages, m => Assert.NotNull(m.CompletedAtUtc));
    }

    [Fact]
    public async Task PagesNewestFirst250AtATime()
    {
        var now = DateTime.UtcNow;
        var recipients = Enumerable.Range(0, 300)
            .Select(i => ($"newest-first-{i:D3}-{Guid.NewGuid():N}@school.test",
                now.AddSeconds(-i), true))
            .ToList();
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, recipients);

        var firstPage = await Sut(ctx).GetEmailStatusesByReferenceAsync(sendId.ToString(), null);
        Assert.Equal(250, firstPage.Messages.Count);
        Assert.True(firstPage.HasMore);

        var lastIdOfFirstPage = firstPage.Messages[^1].Id;
        var secondPage = await Sut(ctx).GetEmailStatusesByReferenceAsync(sendId.ToString(), lastIdOfFirstPage);
        Assert.Equal(50, secondPage.Messages.Count);
        Assert.False(secondPage.HasMore);

        // No overlap and no gap: together the two pages are every id, exactly once.
        var allIds = firstPage.Messages.Select(m => m.Id).Concat(secondPage.Messages.Select(m => m.Id)).ToList();
        Assert.Equal(300, allIds.Distinct().Count());
    }

    [Fact]
    public async Task NonGuidReference_ReturnsEmpty()
    {
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetEmailStatusesByReferenceAsync("list-signup-confirmation", null);

        Assert.Empty(page.Messages);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task IgnoresRowsThatWerentMocked()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx, [("head@school.test", now, true)]);
        await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Mocked, false));

        var page = await Sut(ctx).GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Empty(page.Messages);
    }

    [Fact]
    public async Task IgnoresRowsWithNoNotifyMessageId()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var sendId = await SeedSendAsync(ctx,
        [
            ("head@school.test", now, true),
            ("still-pending@school.test", now, false)
        ]);

        var page = await Sut(ctx).GetEmailStatusesByReferenceAsync(sendId.ToString(), null);

        Assert.Single(page.Messages);
    }
}
