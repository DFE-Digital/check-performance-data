using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The daily purge also deletes finished digest items. The dangerous mistake is deleting an item
/// that a summary still has to carry, so most tests prove what is kept. The cutoff is years in the
/// past, so no other test's rows can match it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SendRecipientPurgeDigestItemTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Cutoff = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Old = Cutoff.AddDays(-10);
    private static readonly DateTime Recent = Cutoff.AddDays(10);

    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _followId = Guid.NewGuid();
    private readonly List<Guid> _sendIds = [];
    private readonly List<Guid> _itemIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"digest-purge-{slug}", Title = "Digest purge page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, UserSub = $"dsi-{_subscriberId:N}", EmailNormalised = $"{_subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = _followId, SubscriberId = _subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationDigestItems.Where(i => _itemIds.Contains(i.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => s.Id == _followId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // One held change on its own page-change send. "gatheredStatus" puts the item on a summary
    // recipient row of that status; null leaves it waiting. A summary whose row is done finished
    // when the item was made, unless "summaryFinishedAtUtc" says when. "cancelled" stops the
    // page-change send.
    private async Task<Guid> SeedItemAsync(
        DateTime createdAtUtc, string? gatheredStatus = null, bool cancelled = false, DateTime? summaryFinishedAtUtc = null,
        DateTime? recipientSentAtUtc = null)
    {
        var changeSendId = Guid.NewGuid();
        var digestSendId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        _sendIds.Add(changeSendId);
        _sendIds.Add(digestSendId);
        _itemIds.Add(itemId);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = changeSendId, Kind = "PageChanged", Subject = "Change", CreatedAtUtc = createdAtUtc,
            RecipientCount = 1, CancelledAtUtc = cancelled ? createdAtUtc.AddHours(1) : null
        });
        Guid? recipientId = null;
        if (gatheredStatus is not null)
        {
            recipientId = Guid.NewGuid();
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = digestSendId, Kind = "Digest", Subject = "Summary", CreatedAtUtc = createdAtUtc, RecipientCount = 1,
                CompletedAtUtc = gatheredStatus is "Pending" or "Sending" ? null : summaryFinishedAtUtc ?? createdAtUtc
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = recipientId.Value, NotificationSendId = digestSendId, Status = gatheredStatus, CreatedAtUtc = createdAtUtc,
                SentAtUtc = recipientSentAtUtc
            });
        }
        await ctx.SaveChangesAsync();

        ctx.NotificationDigestItems.Add(new NotificationDigestItem
        {
            Id = itemId, NotificationSendId = changeSendId, PageSubscriptionId = _followId,
            DigestRecipientId = recipientId, CreatedAtUtc = createdAtUtc
        });
        await ctx.SaveChangesAsync();
        return itemId;
    }

    private async Task<bool> ExistsAsync(Guid itemId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationDigestItems.AnyAsync(i => i.Id == itemId);
    }

    private async Task PurgeAsync(int batchSize = 1000)
    {
        await using var ctx = fixture.CreateContext();
        await new SendRecipientPurgeService(ctx, batchSize).PurgeAsync(Cutoff);
    }

    [Theory]
    [InlineData("Sent")]
    [InlineData("Failed")]
    [InlineData("Skipped")]
    public async Task Purge_DeletesAnOldItemWhoseSummaryIsDone(string status)
    {
        var item = await SeedItemAsync(Old, gatheredStatus: status);

        await PurgeAsync();

        Assert.False(await ExistsAsync(item));
    }

    [Fact]
    public async Task Purge_DeletesAnOldItemOfACancelledSend_BecauseItCanNeverBeSent()
    {
        var item = await SeedItemAsync(Old, cancelled: true);

        await PurgeAsync();

        Assert.False(await ExistsAsync(item));
    }

    [Fact]
    public async Task Purge_KeepsAnOldItemThatStillWaitsForASummary()
    {
        var item = await SeedItemAsync(Old);

        await PurgeAsync();

        Assert.True(await ExistsAsync(item));
    }

    // The summary email is built from its items, so an item on a row that can still be sent stays.
    [Theory]
    [InlineData("Pending")]
    [InlineData("Sending")]
    public async Task Purge_KeepsAnOldItemWhoseSummaryRowIsStillToBeSent(string status)
    {
        var item = await SeedItemAsync(Old, gatheredStatus: status);

        await PurgeAsync();

        Assert.True(await ExistsAsync(item));
    }

    // The summary failed recently, so "Retry failed emails" can still send it again. Its items
    // stay, however old, or the retried summary would list no pages.
    [Fact]
    public async Task Purge_KeepsAnOldItemWhoseSummaryFinishedRecently_SoARetryCanCarryIt()
    {
        var item = await SeedItemAsync(Old, gatheredStatus: "Failed", summaryFinishedAtUtc: Recent);

        await PurgeAsync();

        Assert.True(await ExistsAsync(item));
    }

    // A resend makes the row's send time recent while its send still shows the old finish time.
    // Retention starts again from the resend, for the row and for the items its summary is built from.
    [Fact]
    public async Task Purge_KeepsAnOldItemWhoseSummaryRowWasResentRecently()
    {
        var item = await SeedItemAsync(Old, gatheredStatus: "Sent", recipientSentAtUtc: Recent);

        await PurgeAsync();

        Assert.True(await ExistsAsync(item));
    }

    [Fact]
    public async Task Purge_KeepsARecentFinishedItem()
    {
        var gathered = await SeedItemAsync(Recent, gatheredStatus: "Sent");
        var cancelled = await SeedItemAsync(Recent, cancelled: true);

        await PurgeAsync();

        Assert.True(await ExistsAsync(gathered));
        Assert.True(await ExistsAsync(cancelled));
    }

    [Fact]
    public async Task Purge_WithMoreItemsThanOneBatch_DeletesThemAll_AndKeepsTheWaitingOne()
    {
        var done = new List<Guid>();
        for (var i = 0; i < 5; i++) done.Add(await SeedItemAsync(Old, gatheredStatus: "Sent"));
        done.Add(await SeedItemAsync(Old, cancelled: true));
        var waiting = await SeedItemAsync(Old);

        await PurgeAsync(batchSize: 2);

        foreach (var id in done) Assert.False(await ExistsAsync(id));
        Assert.True(await ExistsAsync(waiting));
    }
}
