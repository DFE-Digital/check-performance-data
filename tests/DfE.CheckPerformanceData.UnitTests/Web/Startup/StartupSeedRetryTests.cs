using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Startup;

/// <summary>
/// Two pods can start together and both seed the same default rows. The second insert then hits
/// the unique index. The start-up task runs the seed again once, in a new scope, where the rows
/// the other pod wrote are seen and skipped. Any other failure stops the start-up as before.
/// </summary>
public sealed class StartupSeedRetryTests
{
    private static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    private static DbUpdateException UniqueViolation() =>
        new("insert failed", new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation));

    [Fact]
    public async Task ASeedThatSucceeds_RunsOnce()
    {
        var runs = 0;

        await StartupTasksExtensions.SeedRetryingOnceOnDuplicateAsync(Services, _ => { runs++; return Task.CompletedTask; });

        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task ADuplicateFromAnotherPod_RunsTheSeedAgainInANewScope()
    {
        var scopes = new List<IServiceProvider>();

        await StartupTasksExtensions.SeedRetryingOnceOnDuplicateAsync(Services, sp =>
        {
            scopes.Add(sp);
            return scopes.Count == 1 ? throw UniqueViolation() : Task.CompletedTask;
        });

        Assert.Equal(2, scopes.Count);
        Assert.NotSame(scopes[0], scopes[1]);
    }

    [Fact]
    public async Task ASecondDuplicate_IsThrown()
    {
        var runs = 0;

        await Assert.ThrowsAsync<DbUpdateException>(() => StartupTasksExtensions.SeedRetryingOnceOnDuplicateAsync(
            Services, _ => { runs++; throw UniqueViolation(); }));

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task AnyOtherFailure_IsThrownWithoutARetry()
    {
        var runs = 0;

        await Assert.ThrowsAsync<DbUpdateException>(() => StartupTasksExtensions.SeedRetryingOnceOnDuplicateAsync(
            Services, _ => { runs++; throw new DbUpdateException("other", new InvalidOperationException()); }));

        Assert.Equal(1, runs);
    }
}
