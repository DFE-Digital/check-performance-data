using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class QueueBacklogMonitorTests
{
    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public async Task A_queue_over_the_depth_for_the_whole_time_logs_one_named_warning()
    {
        var queueAdmin = Substitute.For<IQueueAdminService>();
        queueAdmin.GetQueueDepthsAsync(Arg.Any<CancellationToken>())
            .Returns([new QueueDepth("zendesk", 75, null)]);

        await using var services = new ServiceCollection()
            .AddSingleton(queueAdmin)
            .BuildServiceProvider();

        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var logger = new RecordingLogger<QueueBacklogMonitor>();
        var options = Options.Create(new QueueBacklogOptions
        {
            DepthThreshold = 50,
            SustainedFor = TimeSpan.FromMinutes(15),
        });
        var monitor = new QueueBacklogMonitor(
            services.GetRequiredService<IServiceScopeFactory>(), options, time, logger);

        await monitor.RunOnceAsync(services, CancellationToken.None);
        Assert.Empty(logger.Entries);

        time.Advance(TimeSpan.FromMinutes(15));
        await monitor.RunOnceAsync(services, CancellationToken.None);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(OperationalLog.BacklogSustained, entry.EventId);
        Assert.Equal("QueueBacklogSustained", entry.EventId.Name);
        Assert.Equal(5003, entry.EventId.Id);
        Assert.Equal(
            "Queue backlog: zendesk has held more than 50 messages for 15 minutes (depth now 75)",
            entry.Message.Replace("\"", string.Empty));
        Assert.Equal(new[] { "Depth", "DepthThreshold", "Queue", "SustainedMinutes" }, entry.PropertyNames);
    }

    [Fact]
    public async Task A_sample_that_times_out_is_logged_and_the_monitor_keeps_sampling()
    {
        var calls = 0;
        var queueAdmin = Substitute.For<IQueueAdminService>();
        queueAdmin.GetQueueDepthsAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref calls) == 1
                ? Task.FromException<IReadOnlyList<QueueDepth>>(new TaskCanceledException("timeout"))
                : Task.FromResult<IReadOnlyList<QueueDepth>>([]));

        await using var services = new ServiceCollection()
            .AddSingleton(queueAdmin)
            .BuildServiceProvider();

        var logger = new RecordingLogger<QueueBacklogMonitor>();
        var options = Options.Create(new QueueBacklogOptions { SampleInterval = TimeSpan.FromMilliseconds(20) });
        var monitor = new QueueBacklogMonitor(
            services.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System, logger);

        using var cts = new CancellationTokenSource();
        await monitor.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (calls < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await monitor.StopAsync(CancellationToken.None);

        Assert.True(calls >= 2, "the monitor should sample again after a cancelled sample");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message == "Queue backlog sample failed.");
    }
}
