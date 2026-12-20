using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The count of live links on a person's page judges expiry by the directory's own clock, so a
/// link that is live now is expired when the clock is moved past its expiry.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberDirectoryClockTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _subscriberId = Guid.NewGuid();
    private string Email => $"{_subscriberId:N}@school.test";

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = Email, Origin = "Anonymous", CreatedAtUtc = DateTime.UtcNow
        });
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, EmailNormalised = Email,
            TokenHash = Convert.ToHexString(Guid.NewGuid().ToByteArray()),
            Scope = nameof(SubscriberTokenScope.ConfirmAddress), CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task LiveTokenCount_CountsALinkThatHasNotExpiredByTheClock()
    {
        await using var ctx = fixture.CreateContext();
        var directory = new SubscriberDirectory(ctx, new FixedClock(DateTimeOffset.UtcNow));

        var person = await directory.GetPersonAsync(_subscriberId);

        Assert.Equal(1, person!.LiveTokenCount);
    }

    [Fact]
    public async Task LiveTokenCount_DoesNotCountALinkThatHasExpiredByTheClock()
    {
        await using var ctx = fixture.CreateContext();
        var directory = new SubscriberDirectory(ctx, new FixedClock(DateTimeOffset.UtcNow.AddDays(30)));

        var person = await directory.GetPersonAsync(_subscriberId);

        Assert.Equal(0, person!.LiveTokenCount);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
