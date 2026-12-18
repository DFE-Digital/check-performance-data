using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A revoked confirm link keeps nothing that the sign-up form parked on it: not the names, and not
/// the page the form was on.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class ConfirmLinkRevokerTests(PostgresFixture fixture) : IAsyncLifetime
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
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Revoke_ClearsTheParkedSourcePage_WithTheNames()
    {
        var tokenId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.SubscriberTokens.Add(new SubscriberToken
            {
                Id = tokenId, SubscriberId = _subscriberId, EmailNormalised = Email,
                TokenHash = Convert.ToHexString(Guid.NewGuid().ToByteArray()),
                Scope = nameof(SubscriberTokenScope.ConfirmAddress), CreatedAtUtc = DateTime.UtcNow,
                ExpiresAtUtc = DateTime.UtcNow.AddDays(1),
                PendingFirstName = "Sam", PendingLastName = "Taylor", PendingSourcePageNodeId = Guid.NewGuid()
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        var revoked = await ConfirmLinkRevoker.RevokeAsync(ctx, Email, null, null, null, CancellationToken.None);

        Assert.Equal(1, revoked);
        var row = await ctx.SubscriberTokens.AsNoTracking().SingleAsync(t => t.Id == tokenId);
        Assert.NotNull(row.RevokedAtUtc);
        Assert.Null(row.PendingFirstName);
        Assert.Null(row.PendingLastName);
        Assert.Null(row.PendingSourcePageNodeId);
    }

    [Fact]
    public async Task Revoke_StampsTheTimeFromTheClockItIsGiven()
    {
        var tokenId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2031, 5, 6, 7, 8, 9, TimeSpan.Zero);
        await using (var seed = fixture.CreateContext())
        {
            seed.SubscriberTokens.Add(new SubscriberToken
            {
                Id = tokenId, SubscriberId = _subscriberId, EmailNormalised = Email,
                TokenHash = Convert.ToHexString(Guid.NewGuid().ToByteArray()),
                Scope = nameof(SubscriberTokenScope.ConfirmAddress), CreatedAtUtc = DateTime.UtcNow,
                ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = fixture.CreateContext();
        await ConfirmLinkRevoker.RevokeAsync(
            ctx, Email, null, null, null, CancellationToken.None, new FixedClock(fixedNow));

        var row = await ctx.SubscriberTokens.AsNoTracking().SingleAsync(t => t.Id == tokenId);
        Assert.Equal(fixedNow.UtcDateTime, row.RevokedAtUtc);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
