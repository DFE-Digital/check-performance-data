using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Once a day, deletes rate-limit rows whose window has ended. The table keeps when a window opened,
/// not its length, so the cutoff is the longest window any limit uses. A row older than that cannot
/// belong to an open window. Safe to run on every worker at once: each run deletes the same rows or
/// none. Same loop and two-overload shape as <see cref="UnconfirmedSignupPurgeJob"/>.
/// </summary>
public sealed class RateLimitPurgeJob : BackgroundService
{
    // The notify key check uses a one-hour window that has no setting.
    private static readonly TimeSpan FixedWindow = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RateLimitPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public RateLimitPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<RateLimitPurgeJob> logger,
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
                _logger.LogError(ex, "Rate-limit purge tick failed.");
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
            services.GetRequiredService<IRateLimitPurgeService>(),
            services.GetService<IOptions<NotificationAbuseSettings>>()?.Value ?? new NotificationAbuseSettings(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        IRateLimitPurgeService purge,
        NotificationAbuseSettings settings,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var longest = new[] { FixedWindow, settings.SignupWindow, settings.SignupDayWindow, settings.TestSendWindow, settings.TestSendDayWindow }.Max();
        var cutoff = clock.GetUtcNow().UtcDateTime - longest;

        var deleted = await purge.PurgeEndedWindowsAsync(cutoff, cancellationToken);
        if (deleted > 0)
        {
            _logger.LogInformation("Deleted {Rows} rate-limit rows whose window had ended.", deleted);
        }
    }
}
