using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The preferences link of a person with no DfE Sign-in account. Minting a new link does not end
/// the earlier ones, because the email that carries it may never go out. The earlier links end
/// only when GOV.UK Notify accepts an email with a new link, and only the links made before that
/// email was queued end.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberTokenPreferencesLinkTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly Guid _otherSubscriberId = Guid.NewGuid();
    private readonly List<Guid> _sendIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        foreach (var id in new[] { _subscriberId, _otherSubscriberId })
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, EmailNormalised = $"{id:N}@school.test", Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = new[] { _subscriberId, _otherSubscriberId };
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
    }

    private async Task<string> MintAsync(
        SubscriberTokenScope scope = SubscriberTokenScope.ManagePreferences, Guid? subscriberId = null,
        TimeSpan? age = null)
    {
        await using var ctx = fixture.CreateContext();
        var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(subscriberId ?? _subscriberId, scope);
        if (age is { } ago)
        {
            var hash = SubscriberTokenService.HashForLookup(token);
            await ctx.SubscriberTokens.Where(t => t.TokenHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAtUtc, DateTime.UtcNow - ago));
        }
        return token;
    }

    private async Task<Guid> QueueSendAsync(TimeSpan age)
    {
        var id = Guid.NewGuid();
        _sendIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", Subject = "A page has changed",
            CreatedAtUtc = DateTime.UtcNow - age, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<bool> IsLiveAsync(string token)
    {
        var hash = SubscriberTokenService.HashForLookup(token);
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.AnyAsync(t => t.TokenHash == hash && t.RevokedAtUtc == null);
    }

    private async Task RevokeEarlierAsync(IReadOnlyCollection<string> sent, Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RevokeEarlierPreferencesLinksAsync(sent, sendId);
    }

    [Fact]
    public async Task MintingAPreferencesLink_LeavesTheEarlierOnesLive()
    {
        var first = await MintAsync();
        var second = await MintAsync();

        Assert.True(await IsLiveAsync(first));
        Assert.True(await IsLiveAsync(second));
    }

    [Fact]
    public async Task AnAcceptedEmail_EndsThePreferencesLinksMadeBeforeItWasQueued_ButNotItsOwn()
    {
        var yesterday = await MintAsync(age: TimeSpan.FromDays(1));
        var sendId = await QueueSendAsync(TimeSpan.FromHours(1));
        var sent = await MintAsync();

        await RevokeEarlierAsync([sent], sendId);

        Assert.False(await IsLiveAsync(yesterday));
        Assert.True(await IsLiveAsync(sent));
    }

    // The confirmed page of an open sign-up shows a preferences link, and the same request queues
    // the list welcome. The welcome goes out seconds later. The link on the screen was made after
    // the welcome was queued, so it stays live.
    [Fact]
    public async Task AnAcceptedEmail_LeavesALinkMadeAfterItWasQueuedLive()
    {
        var sendId = await QueueSendAsync(TimeSpan.FromSeconds(5));
        var onScreen = await MintAsync(age: TimeSpan.FromSeconds(4));
        var sent = await MintAsync();

        await RevokeEarlierAsync([sent], sendId);

        Assert.True(await IsLiveAsync(onScreen));
        Assert.True(await IsLiveAsync(sent));
    }

    [Fact]
    public async Task AnAcceptedEmail_LeavesOtherScopesAndOtherSubscribersAlone()
    {
        var unsubscribe = await MintAsync(SubscriberTokenScope.UnsubscribeAll, age: TimeSpan.FromDays(1));
        var other = await MintAsync(subscriberId: _otherSubscriberId, age: TimeSpan.FromDays(1));
        var sendId = await QueueSendAsync(TimeSpan.FromHours(1));
        var sent = await MintAsync();

        await RevokeEarlierAsync([sent], sendId);

        Assert.True(await IsLiveAsync(unsubscribe));
        Assert.True(await IsLiveAsync(other));
    }

    // An email with only an unsubscribe link carries no preferences link, so it replaces none.
    [Fact]
    public async Task AnAcceptedEmailWithNoPreferencesLink_EndsNothing()
    {
        var yesterday = await MintAsync(age: TimeSpan.FromDays(1));
        var sendId = await QueueSendAsync(TimeSpan.FromHours(1));
        var unsubscribe = await MintAsync(SubscriberTokenScope.UnsubscribePage);

        await RevokeEarlierAsync([unsubscribe], sendId);

        Assert.True(await IsLiveAsync(yesterday));
    }

    // The send can be gone by the time the email is accepted. The link that was sent is then the
    // point in time, so the links made before it end.
    [Fact]
    public async Task WhenTheSendIsGone_TheSentLinkIsThePointInTime()
    {
        var yesterday = await MintAsync(age: TimeSpan.FromDays(1));
        var sent = await MintAsync();

        await RevokeEarlierAsync([sent], Guid.NewGuid());

        Assert.False(await IsLiveAsync(yesterday));
        Assert.True(await IsLiveAsync(sent));
    }
}
