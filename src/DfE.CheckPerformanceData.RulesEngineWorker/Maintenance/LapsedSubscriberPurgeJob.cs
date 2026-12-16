using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Once a day, deletes the subscriber rows of people who have had no email updates, and no other
/// activity, for <see cref="RetentionDays"/> days (see <see cref="ILapsedSubscriberPurgeService"/>).
/// The privacy notice says we keep someone's details while they are subscribed; this is the other
/// half of that promise. Safe to run on every worker at once: each run deletes the same rows or
/// none. Same loop and two-overload shape as <see cref="EmailLogRetentionJob"/>.
/// </summary>
public sealed class LapsedSubscriberPurgeJob : BackgroundService
{
    /// <summary>How long a row with nothing to send is kept after its last activity. The privacy
    /// notice names this number: change both together.</summary>
    public const int RetentionDays = 30;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LapsedSubscriberPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public LapsedSubscriberPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<LapsedSubscriberPurgeJob> logger,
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
                _logger.LogError(ex, "Lapsed subscriber purge tick failed.");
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

    // The worker does not register a TimeProvider of its own; the system clock is the default.
    public Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        RunOnceAsync(
            services.GetRequiredService<ILapsedSubscriberPurgeService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        ILapsedSubscriberPurgeService purge, TimeProvider clock, CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-RetentionDays);
        var deleted = await purge.PurgeAsync(cutoff, cancellationToken);
        if (deleted > 0)
        {
            _logger.LogInformation(
                "Deleted {Subscribers} subscribers with no email updates and no activity for {RetentionDays} days.",
                deleted, RetentionDays);
        }
    }
}
