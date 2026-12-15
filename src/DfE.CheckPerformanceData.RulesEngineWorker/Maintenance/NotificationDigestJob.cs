using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Queues the daily and weekly summaries. Every few minutes it asks the gatherer to gather each
/// cadence for the period that is due now. Almost every pass finds the period done and writes
/// nothing; the first pass after the due time queues the summary, and a pass after the worker was
/// down catches up. It only queues rows. The outbox job sends them.
///
/// Both worker replicas run it. That is safe: the gather records a run for each cadence and date
/// behind a unique index and a lock, so one replica queues the summary and the other finds it done.
/// Same loop and two-overload shape as <see cref="NotificationOutboxJob"/>.
/// </summary>
public sealed class NotificationDigestJob : BackgroundService
{
    /// <summary>
    /// A summary goes out within this long of its due time. The pass itself is one cheap query when
    /// there is nothing to do.
    /// </summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationDigestJob> _logger;
    private readonly TimeSpan _interval;

    public NotificationDigestJob(
        IServiceScopeFactory scopeFactory, ILogger<NotificationDigestJob> logger, TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = interval ?? DefaultInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var results = await RunOnceAsync(scope.ServiceProvider, stoppingToken);
                Log(results);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The held changes are still in the table, so the next pass tries again.
                _logger.LogError(ex, "Summary gather failed; will retry on the next pass.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One pass. Gathers both cadences. A failure of one cadence comes back as a failed
    /// result, so the other cadence still runs and its result is still logged.</summary>
    public static Task<IReadOnlyList<DigestGatherResult>> RunOnceAsync(
        IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<INotificationDigestGatherer>().RunAsync(cancellationToken);

    // Ids and counts only: no addresses, no page titles.
    private void Log(IReadOnlyList<DigestGatherResult> results)
    {
        foreach (var r in results)
        {
            switch (r.Status)
            {
                case DigestGatherStatus.Queued:
                    _logger.LogInformation(
                        "Queued {Cadence} summary send {SendId} for {Recipients} recipients with {Items} changes.",
                        r.Cadence, r.SendId, r.Recipients, r.Items);
                    break;
                case DigestGatherStatus.TemplateNotLive:
                    _logger.LogWarning(
                        "No version of the {Cadence} summary template is live; the held changes wait for the next pass.",
                        r.Cadence);
                    break;
                case DigestGatherStatus.Failed:
                    // The held changes are still in the table, so the next pass tries again.
                    _logger.LogError(r.Error, "{Cadence} summary gather failed; will retry on the next pass.", r.Cadence);
                    break;
            }
        }
    }
}
