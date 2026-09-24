using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

[Collection(nameof(PostgresCollection))]
public sealed class SubscriptionReaderTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private SubscriptionReader Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task SeedListAsync(string name, bool isActive)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"reader-{id:N}"[..30], Name = name, IsActive = isActive, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ListsForEditor_AreOpenListsOrderedByName_AndExcludeClosedOnes()
    {
        await SeedListAsync("Zebra updates", isActive: true);
        await SeedListAsync("Alpha updates", isActive: true);
        await SeedListAsync("Retired list", isActive: false);
        await using var ctx = fixture.CreateContext();

        var lists = await Sut(ctx).GetListsForEditorAsync();

        var names = lists.Where(l => l.Name is "Zebra updates" or "Alpha updates" or "Retired list")
            .Select(l => l.Name)
            .ToList();
        Assert.Equal(["Alpha updates", "Zebra updates"], names);
    }
}
