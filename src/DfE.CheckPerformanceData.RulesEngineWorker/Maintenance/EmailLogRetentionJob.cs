using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Deletes email log rows older than the settings-driven retention window
/// (<c>Notifications:EmailLogRetentionDays</c>). The log holds every recipient's address and the
/// full content of each email, so it is kept only as long as it is useful for spotting and
/// resending emails that did not go. Mirrors <see cref="DlqRetentionJob"/>'s loop and two-overload
/// shape so the purge can be driven directly in a test.
/// </summary>
public sealed class EmailLogRetentionJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmailLogRetentionJob> _logger;
    private readonly TimeSpan _interval;

    public EmailLogRetentionJob(
        IServiceScopeFactory scopeFactory,
        ILogger<EmailLogRetentionJob> logger,
        TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromHours(1);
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
                _logger.LogError(ex, "Email log retention tick failed.");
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
            services.GetRequiredService<IEmailLog>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        IEmailLog emailLog,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var retentionDays = await settings.GetIntAsync(SettingKeys.NotificationsEmailLogRetentionDays);
        if (retentionDays <= 0)
        {
            // A zero or negative window puts the cutoff at now or later and would empty the whole
            // log, including emails that have only just failed and still need resending.
            _logger.LogWarning(
                "Email log retention is configured to {RetentionDays} days; skipping the purge. Set Notifications:EmailLogRetentionDays to a positive value.",
                retentionDays);
            return;
        }

        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var purged = await emailLog.PurgeOlderThanAsync(cutoff, cancellationToken);
        if (purged > 0)
        {
            _logger.LogInformation(
                "Purged {PurgedCount} email log rows older than {RetentionDays} days.",
                purged, retentionDays);
        }
    }
}
