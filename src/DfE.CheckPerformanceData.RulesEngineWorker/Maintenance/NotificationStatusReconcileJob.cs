using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Periodically asks GOV.UK Notify how each send it does not yet know the outcome of actually
/// landed, records the answer, and suppresses addresses that prove undeliverable.
///
/// Polls rather than reacting to a callback: the web app runs behind an ingress that hands pods
/// plain HTTP, review apps are per-PR and cannot carry a stable callback URL, and nobody watches
/// delivery in real time. Polling needs nothing the worker does not already hold. Seven days is
/// Notify's own retention window for a notification, so a message that never resolves within it is
/// written "unknown-after-retention" — an honest answer rather than a permanently pending one.
///
/// Both production replicas run this loop safely: <see cref="IDeliveryStatusReconciler"/> claims
/// its batch with a lease (FOR UPDATE SKIP LOCKED) and every write it makes is conditional, so an
/// overlapping or repeated pass records each outcome exactly once even if a lease expires mid-pass.
/// </summary>
public sealed class NotificationStatusReconcileJob : BackgroundService
{
    /// <summary>The wait between passes when no interval is given.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationStatusReconcileJob> _logger;
    private readonly TimeSpan? _intervalOverride;

    public NotificationStatusReconcileJob(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationStatusReconcileJob> logger,
        TimeSpan? interval = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _intervalOverride = interval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
                // A bad pass must not stop the loop: the sends it would have examined are still due
                // and the next tick tries again.
                _logger.LogError(ex, "Delivery status reconciliation failed; will retry on the next tick.");
            }

            try
            {
                await Task.Delay(_intervalOverride ?? DefaultInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>One pass, resolved from the container.</summary>
    public static Task<ReconcileSummary> RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        RunOnceAsync(
            services.GetRequiredService<IDeliveryStatusReconciler>(),
            (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().UtcDateTime,
            cancellationToken);

    /// <summary>One pass against a directly-supplied reconciler and clock, for tests.</summary>
    public static Task<ReconcileSummary> RunOnceAsync(
        IDeliveryStatusReconciler reconciler, DateTime nowUtc, CancellationToken cancellationToken) =>
        reconciler.ReconcileDueAsync(nowUtc, cancellationToken);
}
