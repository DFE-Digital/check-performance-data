using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Once a day, deletes the recipient rows of notification sends that finished more than
/// <c>Notifications:SendRecipientRetentionDays</c> ago. A recipient row links a subscriber to one
/// email, so it is kept only as long as the send history and statistics need it. The send itself
/// stays, with its subject, its recipient count and the date its rows were deleted, until
/// <see cref="NotificationHistoryPurgeJob"/> deletes it. Safe to run on
/// every worker at once: each run deletes the same rows or none. Same loop and two-overload shape as
/// <see cref="EmailLogRetentionJob"/>.
/// </summary>
public sealed class SendRecipientPurgeJob : BackgroundService
{
    /// <summary>
    /// The delivery status check needs the rows for up to eight days after a send, and "Retry
    /// failed emails" needs the failed rows. A shorter setting is refused.
    /// </summary>
    public const int MinimumRetentionDays = NotificationRetention.SendRecipientLeastDays;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SendRecipientPurgeJob> _logger;
    private readonly TimeSpan _interval;

    public SendRecipientPurgeJob(
        IServiceScopeFactory scopeFactory,
        ILogger<SendRecipientPurgeJob> logger,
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
                _logger.LogError(ex, "Send recipient purge tick failed.");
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
            services.GetRequiredService<ISendRecipientPurgeService>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        ISendRecipientPurgeService purge,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var retentionDays = await settings.GetIntAsync(SettingKeys.NotificationsSendRecipientRetentionDays);
        if (retentionDays < MinimumRetentionDays)
        {
            _logger.LogWarning(
                "Send recipient retention is configured to {RetentionDays} days, below the minimum of {MinimumDays}; skipping the purge. Set Notifications:SendRecipientRetentionDays to {MinimumDays} or more.",
                retentionDays, MinimumRetentionDays, MinimumRetentionDays);
            return;
        }

        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var deleted = await purge.PurgeAsync(cutoff, cancellationToken);
        if (deleted > 0)
        {
            _logger.LogInformation(
                "Deleted {Rows} recipient rows of sends that finished more than {RetentionDays} days ago.",
                deleted, retentionDays);
        }
    }
}
