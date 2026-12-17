using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Once a day, deletes the headers of notification sends that finished more than
/// <c>Notifications:HistoryRetentionDays</c> ago and have no recipient row left, and the
/// subscription events older than that (see <see cref="INotificationHistoryPurgeService"/>).
/// Safe to run on every worker at once: each run deletes the same rows or none. Same loop and
/// two-overload shape as <see cref="SendRecipientPurgeJob"/>.
/// </summary>
public sealed class NotificationHistoryPurgeJob : BackgroundService
{
    /// <summary>
    /// Longer than the widest range of the statistics page, so that page never shows a period
    /// whose data is deleted. A shorter setting is refused.
    /// </summary>
    public const int MinimumRetentionDays = NotificationRetention.HistoryLeastDays;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationHistoryPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public NotificationHistoryPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationHistoryPurgeJob> logger,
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
                _logger.LogError(ex, "Notification history purge tick failed.");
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
            services.GetRequiredService<ISettingService>(),
            services.GetRequiredService<INotificationHistoryPurgeService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        INotificationHistoryPurgeService purge,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var retentionDays = await settings.GetIntAsync(SettingKeys.NotificationsHistoryRetentionDays);
        if (retentionDays < MinimumRetentionDays)
        {
            _logger.LogWarning(
                "Notification history retention is configured to {RetentionDays} days, below the minimum of {MinimumDays}; skipping the purge. Set Notifications:HistoryRetentionDays to {MinimumDays} or more.",
                retentionDays, MinimumRetentionDays, MinimumRetentionDays);
            return;
        }

        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var deleted = await purge.PurgeAsync(cutoff, cancellationToken);
        if (deleted.Sends > 0 || deleted.Events > 0)
        {
            _logger.LogInformation(
                "Deleted {Sends} send records and {Events} subscription events older than {RetentionDays} days.",
                deleted.Sends, deleted.Events, retentionDays);
        }
    }
}
