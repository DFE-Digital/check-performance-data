using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Periodically bounds dead-letter growth and surfaces queue health. On each tick it
/// purges dead-letter rows older than the settings-driven retention window (the admin
/// action audit trail is kept independently of the messages it describes), emits
/// structured signals for queue depth, dead-letter depth and oldest-message age. When the
/// dead-letter depth is above the configured threshold it emails the configured recipients
/// through GOV.UK Notify, at most once in each alert interval across all workers. The alert
/// carries the depth metadata only.
/// </summary>
public sealed class DlqRetentionJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DlqRetentionJob> _logger;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _timeProvider;

    public DlqRetentionJob(
        IServiceScopeFactory scopeFactory,
        ILogger<DlqRetentionJob> logger,
        TimeSpan? interval = null,
        TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromHours(1);
        _timeProvider = timeProvider ?? TimeProvider.System;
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
                _logger.LogError(ex, "Dead-letter retention tick failed.");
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
            services.GetRequiredService<ISettingService>(),
            services.GetRequiredService<IQueueAdminService>(),
            services.GetRequiredService<INotifyService>(),
            services.GetRequiredService<IDeadLetterAlertThrottle>(),
            cancellationToken);

    public async Task RunOnceAsync(
        ISettingService settings,
        IQueueAdminService queueAdmin,
        INotifyService notifyService,
        IDeadLetterAlertThrottle alertThrottle,
        CancellationToken cancellationToken)
    {
        var retentionDays = await settings.GetIntAsync(SettingKeys.DlqRetentionDays);
        if (retentionDays <= 0)
        {
            // A zero or negative retention computes a cutoff of "now" (or the future) and would
            // delete the entire dead-letter queue. Refuse it and skip the purge rather than
            // silently wipe the DLQ on the next tick; the depth signals and alert below still run.
            _logger.LogWarning(
                "Dead-letter retention is configured to {RetentionDays} days; skipping the purge to avoid wiping the dead-letter queue. Set Dlq:RetentionDays to a positive value.",
                retentionDays);
        }
        else
        {
            var purged = await queueAdmin.PurgeExpiredAsync(TimeSpan.FromDays(retentionDays), cancellationToken);
            if (purged > 0)
            {
                _logger.LogInformation(
                    "Purged {PurgedCount} dead-letter messages older than {RetentionDays} days.",
                    purged, retentionDays);
            }
        }

        var depths = await queueAdmin.GetQueueDepthsAsync(cancellationToken);
        foreach (var depth in depths)
        {
            _logger.LogInformation(
                "Queue depth signal: Queue={Queue} Depth={Depth} OldestMessageAgeSeconds={OldestAgeSeconds}",
                depth.QueueName, depth.Depth, depth.OldestMessageAge?.TotalSeconds);
        }

        var dlqDepth = await queueAdmin.GetDlqCountAsync(cancellationToken);
        _logger.LogInformation("Dead-letter depth signal: DlqDepth={DlqDepth}", dlqDepth);

        await AlertAsync(dlqDepth, settings, notifyService, alertThrottle, cancellationToken);
    }

    private async Task AlertAsync(
        int dlqDepth,
        ISettingService settings,
        INotifyService notifyService,
        IDeadLetterAlertThrottle alertThrottle,
        CancellationToken cancellationToken)
    {
        var threshold = await settings.GetIntAsync(SettingKeys.DlqAlertThreshold);
        if (dlqDepth <= threshold)
        {
            await alertThrottle.ResetAsync(cancellationToken);
            return;
        }

        var recipients = DeadLetterAlert.ParseRecipients(await settings.GetValueAsync(SettingKeys.DlqAlertRecipients));
        if (recipients.Count == 0)
        {
            _logger.LogWarning(
                "Dead-letter depth {DlqDepth} crossed the alert threshold {Threshold} but no alert recipients are configured.",
                dlqDepth, threshold);
            return;
        }

        var interval = DeadLetterAlert.ResolveInterval(await settings.GetIntAsync(SettingKeys.DlqAlertIntervalHours));
        if (!await alertThrottle.TryClaimAsync(_timeProvider.GetUtcNow().UtcDateTime, interval, cancellationToken))
        {
            _logger.LogInformation(
                "Dead-letter depth {DlqDepth} is above the alert threshold {Threshold}; an alert was already sent in the last {IntervalHours} hour(s).",
                dlqDepth, threshold, interval.TotalHours);
            return;
        }

        _logger.LogWarning(
            "Dead-letter depth {DlqDepth} crossed the alert threshold {Threshold}; alerting {RecipientCount} recipient(s).",
            dlqDepth, threshold, recipients.Count);

        if (!await SendToAnyAsync(recipients, dlqDepth, threshold, notifyService, alertThrottle, cancellationToken))
        {
            _logger.LogWarning("No dead-letter alert email was accepted; the next tick tries again.");
            await alertThrottle.ResetAsync(cancellationToken);
        }
    }

    private async Task<bool> SendToAnyAsync(
        IReadOnlyList<string> recipients, int dlqDepth, int threshold, INotifyService notifyService,
        IDeadLetterAlertThrottle alertThrottle, CancellationToken cancellationToken)
    {
        var anyAccepted = false;
        foreach (var recipient in recipients)
        {
            // A stop ends the alerts here; the addresses not reached are alerted on the next run.
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                anyAccepted |= await notifyService.SendDlqThresholdEmailAsync(recipient, dlqDepth, threshold);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A stop before any alert was accepted must not keep the claim, or the next run
                // would stay quiet for a whole interval. The reset cannot use the stopped token.
                if (!anyAccepted)
                    await alertThrottle.ResetAsync(CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to send the dead-letter alert to a recipient; continuing with the rest.");
            }
        }

        return anyAccepted;
    }
}
