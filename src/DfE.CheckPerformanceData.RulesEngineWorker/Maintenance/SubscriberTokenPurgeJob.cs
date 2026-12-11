using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Once a day, deletes subscriber tokens that have passed their expiry. An expired token already
/// does nothing, so this only keeps the table from holding a hash for every link ever sent. Safe to
/// run on every worker at once: each run deletes the same rows or none. Same loop and two-overload
/// shape as <see cref="RateLimitPurgeJob"/>.
/// </summary>
public sealed class SubscriberTokenPurgeJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SubscriberTokenPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public SubscriberTokenPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<SubscriberTokenPurgeJob> logger,
        TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromHours(24);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber token purge tick failed.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        RunOnceAsync(
            services.GetRequiredService<ISubscriberTokenPurgeService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        ISubscriberTokenPurgeService purge,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var deleted = await purge.PurgeExpiredAsync(clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (deleted > 0)
        {
            _logger.LogInformation("Deleted {Rows} expired subscriber tokens.", deleted);
        }
    }
}
