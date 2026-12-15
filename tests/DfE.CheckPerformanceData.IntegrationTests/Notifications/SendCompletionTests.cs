using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The one rule for when a send is finished. A row that waits or is being sent keeps the send
/// open, and so does a held change that no summary has taken yet.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SendCompletionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _followId = Guid.NewGuid();
    private readonly List<Guid> _sendIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"send-completion-{slug}", Title = "Send completion page",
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
        await ctx.NotificationDigestItems.Where(i => _sendIds.Contains(i.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => s.Id == _followId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // One send with one row of the given status. A held change is added when asked, gathered or not.
    private async Task<Guid> SendAsync(string status, bool heldItem = false, bool gathered = false, DateTime? completedAtUtc = null)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var rowId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = NotificationSendKinds.PageChanged, PageNodeId = _pageId, Subject = "Page updated",
            CreatedAtUtc = Now.AddHours(-1), RecipientCount = 1, CompletedAtUtc = completedAtUtc
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = rowId, NotificationSendId = sendId, SubscriberId = _subscriberId, Status = status,
            SkipReason = heldItem ? NotificationRecipientStates.HeldForDigest : null, CreatedAtUtc = Now.AddHours(-1)
        });
        if (heldItem)
        {
            ctx.NotificationDigestItems.Add(new NotificationDigestItem
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, PageSubscriptionId = _followId,
                DigestRecipientId = gathered ? rowId : null, CreatedAtUtc = Now.AddHours(-1)
            });
        }

        await ctx.SaveChangesAsync();
        return sendId;
    }

    private async Task<DateTime?> CompleteAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await SendCompletion.CompleteDrainedAsync(ctx, ctx.NotificationSends.Where(s => s.Id == sendId), Now, CancellationToken.None);
        return await ctx.NotificationSends.Where(s => s.Id == sendId).Select(s => s.CompletedAtUtc).SingleAsync();
    }

    [Theory]
    [InlineData("Sent")]
    [InlineData("Failed")]
    [InlineData("Skipped")]
    public async Task ASendWithNoRowWaiting_IsFinished(string status) =>
        Assert.Equal(Now, await CompleteAsync(await SendAsync(status)));

    [Theory]
    [InlineData("Pending")]
    [InlineData("Sending")]
    public async Task ARowThatWaitsOrIsBeingSent_KeepsTheSendOpen(string status) =>
        Assert.Null(await CompleteAsync(await SendAsync(status)));

    [Fact]
    public async Task AHeldChangeThatNoSummaryTookYet_KeepsTheSendOpen() =>
        Assert.Null(await CompleteAsync(await SendAsync("Skipped", heldItem: true)));

    [Fact]
    public async Task AHeldChangeThatASummaryTook_LetsTheSendFinish() =>
        Assert.Equal(Now, await CompleteAsync(await SendAsync("Skipped", heldItem: true, gathered: true)));

    [Fact]
    public async Task ASendAlreadyFinished_KeepsItsTime()
    {
        var earlier = Now.AddMinutes(-30);
        Assert.Equal(earlier, await CompleteAsync(await SendAsync("Sent", completedAtUtc: earlier)));
    }

    [Fact]
    public async Task OnlyTheSendsGivenAreChecked()
    {
        var other = await SendAsync("Sent");
        await CompleteAsync(await SendAsync("Sent"));

        await using var ctx = fixture.CreateContext();
        Assert.Null(await ctx.NotificationSends.Where(s => s.Id == other).Select(s => s.CompletedAtUtc).SingleAsync());
    }
}
