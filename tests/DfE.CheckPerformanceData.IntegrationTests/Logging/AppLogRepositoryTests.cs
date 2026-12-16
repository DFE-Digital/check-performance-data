using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Logging;

[Collection(nameof(PostgresCollection))]
public sealed class AppLogRepositoryTests(PostgresFixture fixture)
{
    private static AppLogDto Log(DateTime timestamp, string message) => new()
    {
        Id = 0,
        Timestamp = timestamp,
        Level = "Warning",
        Category = "Tests.AppLogRepositoryTests",
        Message = message,
    };

    private static async Task SeedAsync(PostgresFixture fixture, params AppLogDto[] logs)
    {
        await using var context = fixture.CreateContext();
        await new AppLogRepository(context).BulkInsertAsync(logs, CancellationToken.None);
    }

    [Fact]
    public async Task BulkInsertAsync_WritesTheRows_AndNoAuditEntryForThem()
    {
        var marker = Guid.NewGuid().ToString();
        await using var before = fixture.CreateContext();
        var auditedBefore = await before.AuditEntries.CountAsync(a => a.EntityType == nameof(AppLog));

        await SeedAsync(fixture, Log(DateTime.UtcNow, $"{marker}-1"), Log(DateTime.UtcNow, $"{marker}-2"));

        await using var after = fixture.CreateContext();
        Assert.Equal(2, await after.AppLogs.CountAsync(a => a.Message.StartsWith(marker)));
        Assert.Equal(auditedBefore, await after.AuditEntries.CountAsync(a => a.EntityType == nameof(AppLog)));
    }

    [Fact]
    public async Task SaveChangesAsync_StillAuditsAnOrdinaryEntity()
    {
        var key = $"audit-check-{Guid.NewGuid()}";
        await using (var context = fixture.CreateContext())
        {
            context.Settings.Add(new Setting { Key = key, Value = "1" });
            await context.SaveChangesAsync();
        }

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.AuditEntries.AnyAsync(a => a.EntityType == nameof(Setting) && a.EntityId == key));
    }

    [Fact]
    public async Task DeleteOlderThanAsync_DeletesOnlyRowsBeforeTheCutoff()
    {
        var marker = Guid.NewGuid().ToString();
        var cutoff = new DateTime(1971, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedAsync(fixture,
            Log(cutoff.AddDays(-2), $"{marker}-old"),
            Log(cutoff, $"{marker}-on-cutoff"),
            Log(cutoff.AddDays(2), $"{marker}-new"));

        await using var context = fixture.CreateContext();
        var deleted = await new AppLogRepository(context)
            .DeleteOlderThanAsync(cutoff, batchSize: 100, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var remaining = await verify.AppLogs.Where(a => a.Message.StartsWith(marker)).Select(a => a.Message).ToListAsync();
        Assert.True(deleted >= 1);
        Assert.DoesNotContain($"{marker}-old", remaining);
        Assert.Contains($"{marker}-on-cutoff", remaining);
        Assert.Contains($"{marker}-new", remaining);
    }

    [Fact]
    public async Task DeleteOlderThanAsync_DeletesAtMostBatchSize_OldestFirst()
    {
        var marker = Guid.NewGuid().ToString();
        var cutoff = new DateTime(1972, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var clear = fixture.CreateContext())
        {
            await clear.AppLogs.Where(a => a.Timestamp < cutoff).ExecuteDeleteAsync();
        }

        await SeedAsync(fixture,
            Log(cutoff.AddDays(-1), $"{marker}-newest"),
            Log(cutoff.AddDays(-3), $"{marker}-oldest"),
            Log(cutoff.AddDays(-2), $"{marker}-middle"));

        await using var context = fixture.CreateContext();
        var deleted = await new AppLogRepository(context)
            .DeleteOlderThanAsync(cutoff, batchSize: 2, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var remaining = await verify.AppLogs.Where(a => a.Message.StartsWith(marker)).Select(a => a.Message).ToListAsync();
        Assert.Equal(2, deleted);
        Assert.Equal([$"{marker}-newest"], remaining);
    }

    [Fact]
    public async Task DeleteOlderThanAsync_WithNothingEligible_ReturnsZero()
    {
        await using var context = fixture.CreateContext();

        var deleted = await new AppLogRepository(context)
            .DeleteOlderThanAsync(new DateTime(1960, 1, 1, 0, 0, 0, DateTimeKind.Utc), 100, CancellationToken.None);

        Assert.Equal(0, deleted);
    }
}
