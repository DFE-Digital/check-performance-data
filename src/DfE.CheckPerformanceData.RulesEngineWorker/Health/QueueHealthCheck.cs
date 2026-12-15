using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Health;

/// <summary>
/// Readiness probe for the worker's data plane: confirms the database is reachable and
/// that a cheap queue poll succeeds. A worker that cannot reach its queue store cannot
/// make progress, so this reports unhealthy and lets the orchestrator restart it rather
/// than leaving a stuck process running.
///
/// The database work runs in its own scope and the check stops waiting when the token is
/// cancelled, because Npgsql and EF Core can ignore the token while the server does not answer.
///
/// Responses carry status only — no connection strings, queue payloads or pupil data —
/// so an exposed health port discloses nothing beyond reachability.
/// </summary>
public sealed class QueueHealthCheck : IHealthCheck
{
    private readonly IServiceScopeFactory _scopeFactory;

    public QueueHealthCheck(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    /// <inheritdoc cref="IHealthCheck.CheckHealthAsync(HealthCheckContext, CancellationToken)" />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var work = CheckDatabaseAsync(cancellationToken);
            _ = work.ContinueWith(
                abandoned => _ = abandoned.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return await work.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Deliberately do not surface the exception message or data: it can carry the
            // connection string or other internal detail that must not leak over the probe.
            return HealthCheckResult.Unhealthy("Queue store is unreachable.");
        }
    }

    private async Task<HealthCheckResult> CheckDatabaseAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        var queueService = scope.ServiceProvider.GetRequiredService<IQueueService>();

        if (!await dbContext.Database.CanConnectAsync(cancellationToken))
        {
            return HealthCheckResult.Unhealthy("Database is unreachable.");
        }

        await queueService.GetQueueDepthsAsync(cancellationToken);

        return HealthCheckResult.Healthy("Database reachable and queue poll succeeded.");
    }
}
