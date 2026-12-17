using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Queue;

[Collection(nameof(PostgresCollection))]
public sealed class DeadLetterAlertThrottleTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    public Task InitializeAsync() => ClearAsync();

    public Task DisposeAsync() => ClearAsync();

    private async Task ClearAsync()
    {
        await using var context = fixture.CreateContext();
        await context.Settings.Where(s => s.Key == DeadLetterAlertThrottle.LastSentAtKey).ExecuteDeleteAsync();
    }

    private async Task<bool> ClaimAsync(DateTime nowUtc)
    {
        await using var context = fixture.CreateContext();
        return await new DeadLetterAlertThrottle(context).TryClaimAsync(nowUtc, Interval, CancellationToken.None);
    }

    [Fact]
    public async Task Claim_IsGivenOncePerInterval()
    {
        Assert.True(await ClaimAsync(Now));
        Assert.False(await ClaimAsync(Now.AddHours(1)));
        Assert.False(await ClaimAsync(Now.Add(Interval).AddSeconds(-1)));
        Assert.True(await ClaimAsync(Now.Add(Interval)));
        Assert.False(await ClaimAsync(Now.Add(Interval).AddHours(1)));
    }

    [Fact]
    public async Task Reset_LetsTheNextClaimThrough()
    {
        Assert.True(await ClaimAsync(Now));

        await using (var context = fixture.CreateContext())
        {
            await new DeadLetterAlertThrottle(context).ResetAsync(CancellationToken.None);
        }

        Assert.True(await ClaimAsync(Now.AddMinutes(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workers_ThatClaimAtTheSameTime_GetOneClaimBetweenThem(bool anEarlierAlertExists)
    {
        if (anEarlierAlertExists)
        {
            Assert.True(await ClaimAsync(Now.AddDays(-2)));
        }

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ClaimAsync(Now)));

        Assert.Single(claims, claimed => claimed);
    }
}
