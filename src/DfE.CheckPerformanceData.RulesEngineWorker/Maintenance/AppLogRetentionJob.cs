using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Purges application log rows older than the settings-driven retention window. Deletes the
/// oldest rows in capped batches so a large backlog never becomes one long transaction.
/// Mirrors <see cref="MetricsRetentionJob"/>'s loop and two-overload shape so the inner purge
/// can be driven directly in a test.
/// </summary>
public sealed class AppLogRetentionJob : BackgroundService
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(AppLogRetention.DefaultIntervalMinutes);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AppLogRetentionJob> _logger;
    private readonly TimeSpan? _intervalOverride;
    private readonly TimeProvider _timeProvider;

    public AppLogRetentionJob(
        IServiceScopeFactory scopeFactory,
        ILogger<AppLogRetentionJob> logger,
        TimeSpan? interval = null,
        TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _intervalOverride = interval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = _intervalOverride ?? DefaultInterval;

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);

                if (_intervalOverride is null)
                {
                    interval = await ResolveIntervalAsync(scope.ServiceProvider.GetRequiredService<ISettingService>());
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Application log retention tick failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public static async Task<TimeSpan> ResolveIntervalAsync(ISettingService settings) =>
        TimeSpan.FromMinutes(AppLogRetention.ResolveIntervalMinutes(
            await settings.GetIntAsync(SettingKeys.AppLogsRetentionIntervalMinutes)));

    public Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        RunOnceAsync(
            services.GetRequiredService<ISettingService>(),
            services.GetRequiredService<IAppLogRepository>(),
            services.GetRequiredService<IOptions<AppLogRetentionOptions>>().Value,
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        IAppLogRepository repository,
        AppLogRetentionOptions options,
        CancellationToken cancellationToken)
    {
        var retentionDays = AppLogRetention.ClampDays(
            await settings.GetIntAsync(SettingKeys.AppLogsRetentionDays));
        var cutoffUtc = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-retentionDays);

        var purged = 0;
        for (var batch = 0; batch < options.MaxBatchesPerRun; batch++)
        {
            var deleted = await repository.DeleteOlderThanAsync(cutoffUtc, options.BatchSize, cancellationToken);
            purged += deleted;
            if (deleted < options.BatchSize) break;
        }

        if (purged > 0)
        {
            _logger.LogInformation(
                "Purged {PurgedCount} application log entries older than {RetentionDays} days.",
                purged, retentionDays);
        }
    }
}
