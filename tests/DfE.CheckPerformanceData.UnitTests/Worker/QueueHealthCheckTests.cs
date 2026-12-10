using System.Data.Common;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class QueueHealthCheckTests
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ExpectedWithin = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(10);

    private sealed class NeverOpensInterceptor : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            new(new TaskCompletionSource<InterceptionResult>().Task);
    }

    [Fact]
    public async Task A_check_stops_waiting_when_the_token_is_cancelled_even_if_the_database_call_ignores_it()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<ICurrentUserService>());
        services.AddSingleton(Substitute.For<IQueueService>());
        services.AddDbContext<PortalDbContext>(options => options
            .UseNpgsql("Host=localhost;Database=model-only")
            .AddInterceptors(new NeverOpensInterceptor()));
        await using var container = services.BuildServiceProvider();
        var check = new QueueHealthCheck(container.GetRequiredService<IServiceScopeFactory>());
        using var request = new CancellationTokenSource(TokenLifetime);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            check.CheckHealthAsync(new HealthCheckContext(), request.Token).WaitAsync(TestGuard));

        Assert.True(stopwatch.Elapsed < ExpectedWithin, $"The check took {stopwatch.Elapsed}.");
    }
}
