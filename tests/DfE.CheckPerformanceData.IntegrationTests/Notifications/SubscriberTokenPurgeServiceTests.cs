using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting expired subscriber tokens. The dangerous mistake is deleting a token that still works,
/// because that kills the unsubscribe link in somebody's inbox, so most of these tests prove what is kept.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberTokenPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

    private readonly Guid _subscriberId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, UserSub = $"dsi-{_subscriberId:N}", EmailNormalised = $"{_subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
    }

    private async Task SeedAsync(string name, DateTime? expiresAtUtc, string scope = "UnsubscribeAll")
    {
        await using var ctx = fixture.CreateContext();
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, TokenHash = $"{name}|{Guid.NewGuid():N}",
            Scope = scope, CreatedAtUtc = Now.AddYears(-2), ExpiresAtUtc = expiresAtUtc
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<List<string>> RemainingAsync()
    {
        await using var ctx = fixture.CreateContext();
        return (await ctx.SubscriberTokens.Where(t => t.SubscriberId == _subscriberId)
                .Select(t => t.TokenHash).ToListAsync())
            .Select(h => h[..h.IndexOf('|')]).Order().ToList();
    }

    private async Task<int> PurgeAsync(int batchSize = 1000, CancellationToken cancellationToken = default)
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenPurgeService(ctx, batchSize).PurgeExpiredAsync(Now, cancellationToken);
    }

    [Fact]
    public async Task Purge_DeletesExpiredTokensOfEveryScope_AndKeepsTheOthers()
    {
        await SeedAsync("expired-all", Now.AddDays(-1));
        await SeedAsync("expired-prefs", Now.AddSeconds(-1), "ManagePreferences");
        await SeedAsync("expired-confirm", Now.AddMinutes(-5), "ConfirmAddress");
        await SeedAsync("expires-now", Now);
        await SeedAsync("live", Now.AddMonths(6));
        await SeedAsync("never", null);

        var deleted = await PurgeAsync();

        Assert.Equal(3, deleted);
        Assert.Equal(["expires-now", "live", "never"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WithNothingExpired_ReturnsZeroAndChangesNothing()
    {
        await SeedAsync("live", Now.AddDays(1));

        Assert.Equal(0, await PurgeAsync());
        Assert.Equal(["live"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WithMoreRowsThanOneBatch_DeletesThemAll()
    {
        for (var i = 0; i < 7; i++) await SeedAsync($"old{i}", Now.AddDays(-1));
        await SeedAsync("live", Now.AddDays(1));

        Assert.Equal(7, await PurgeAsync(batchSize: 3));
        Assert.Equal(["live"], await RemainingAsync());
    }

    [Fact]
    public async Task Purge_WhenAlreadyCancelled_ThrowsAndDeletesNothing()
    {
        await SeedAsync("old", Now.AddDays(-1));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PurgeAsync(cancellationToken: cts.Token));

        Assert.Equal(["old"], await RemainingAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Purge_WithABatchSizeBelowOne_Throws(int batchSize)
    {
        await using var ctx = fixture.CreateContext();

        Assert.Throws<ArgumentOutOfRangeException>(() => new SubscriberTokenPurgeService(ctx, batchSize));
    }
}
