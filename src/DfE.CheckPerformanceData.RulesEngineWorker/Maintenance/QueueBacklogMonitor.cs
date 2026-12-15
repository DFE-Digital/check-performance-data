using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Queue;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;

/// <summary>
/// Reads the queue depths on a timer and logs <c>QueueBacklogSustained</c> for each queue that
/// has stayed over the configured depth for the configured time.
/// </summary>
public sealed class QueueBacklogMonitor : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly QueueBacklogOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<QueueBacklogMonitor> _logger;
    private readonly QueueBacklogTracker _tracker = new();

    public QueueBacklogMonitor(
        IServiceScopeFactory scopeFactory,
        IOptions<QueueBacklogOptions> options,
        TimeProvider timeProvider,
        ILogger<QueueBacklogMonitor> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.SampleInterval, _timeProvider);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SampleSafelyAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
    }

    public async Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var depths = await services.GetRequiredService<IQueueAdminService>()
            .GetQueueDepthsAsync(cancellationToken);

        foreach (var backlog in _tracker.Observe(depths, _options, _timeProvider.GetUtcNow()))
        {
            _logger.QueueBacklogSustained(
                backlog.QueueName, backlog.Depth, _options.DepthThreshold, backlog.Duration);
        }
    }

    private async Task SampleSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await RunOnceAsync(scope.ServiceProvider, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Queue backlog sample failed.");
        }
    }
}
