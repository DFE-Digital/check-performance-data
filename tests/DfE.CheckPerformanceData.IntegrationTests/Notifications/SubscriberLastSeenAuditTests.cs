using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A sign-in that only refreshes a subscriber's last-seen time writes no audit row. Any other change
/// to the row is audited as before.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberLastSeenAuditTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _id = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _id, UserSub = $"dsi-{_id:N}", EmailNormalised = $"seen-{_id:N}@example.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        // Audit rows cannot be deleted. Each test uses its own subscriber id, so they never collide.
        await ctx.Subscribers.Where(s => s.Id == _id).ExecuteDeleteAsync();
    }

    private async Task<int> UpdateAuditsAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.AuditEntries.CountAsync(
            a => a.EntityType == nameof(Subscriber) && a.EntityId == _id.ToString() && a.Action == "Update");
    }

    private async Task ChangeAsync(Action<Subscriber> change)
    {
        await using var ctx = fixture.CreateContext();
        var row = await ctx.Subscribers.SingleAsync(s => s.Id == _id);
        change(row);
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ALastSeenRefreshAlone_IsNotAudited()
    {
        await ChangeAsync(s => s.LastSeenAtUtc = DateTime.UtcNow);

        Assert.Equal(0, await UpdateAuditsAsync());
    }

    [Fact]
    public async Task ALastSeenRefreshWithAnotherChange_IsAudited()
    {
        await ChangeAsync(s =>
        {
            s.LastSeenAtUtc = DateTime.UtcNow;
            s.OrganisationName = "A renamed school";
        });

        Assert.Equal(1, await UpdateAuditsAsync());
    }
}
