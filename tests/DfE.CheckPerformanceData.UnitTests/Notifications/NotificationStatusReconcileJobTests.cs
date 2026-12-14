using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationStatusReconcileJobTests
{
    [Fact]
    public async Task RunOnce_DelegatesToTheReconcilerWithTheCurrentTime()
    {
        var reconciler = Substitute.For<IDeliveryStatusReconciler>();
        reconciler.ReconcileDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new ReconcileSummary(0, 0, 0, 0, 0, 0));

        await NotificationStatusReconcileJob.RunOnceAsync(reconciler, DateTime.UtcNow, CancellationToken.None);

        // A generous margin: the WSL host this runs on has been observed stepping its wall clock
        // backwards by a couple of seconds, so a tight sub-second window is not reliable here.
        await reconciler.Received(1).ReconcileDueAsync(
            Arg.Is<DateTime>(t => Math.Abs((t - DateTime.UtcNow).TotalMinutes) < 1), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ASingleFailingPass_DoesNotStopTheLoop()
    {
        var reconciler = Substitute.For<IDeliveryStatusReconciler>();
        var calls = 0;
        reconciler.ReconcileDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var thisCall = Interlocked.Increment(ref calls);
                if (thisCall == 1) throw new InvalidOperationException("simulated failure");
                return Task.FromResult(new ReconcileSummary(0, 0, 0, 0, 0, 0));
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => reconciler);
        await using var provider = services.BuildServiceProvider();

        var job = new NotificationStatusReconcileJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<NotificationStatusReconcileJob>.Instance,
            interval: TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (calls < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(calls >= 2, "the loop should keep running after one pass throws");
    }

    [Fact]
    public async Task WithNoIntervalOverride_RunsOnePassAtStart_ThenWaitsForTheNextTick()
    {
        var reconciler = Substitute.For<IDeliveryStatusReconciler>();
        var calls = 0;
        reconciler.ReconcileDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new ReconcileSummary(0, 0, 0, 0, 0, 0));
            });
        var services = new ServiceCollection();
        services.AddScoped(_ => reconciler);
        await using var provider = services.BuildServiceProvider();
        var job = new NotificationStatusReconcileJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<NotificationStatusReconcileJob>.Instance);

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (calls < 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await Task.Delay(300);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(1, calls);
    }

    [Fact]
    public void TheDefaultInterval_IsFifteenMinutes()
    {
        // The wait is Task.Delay with the real clock and there is no clock seam to advance, so a
        // pass cannot be timed in a test. The closest seam is the field the loop waits on: the
        // value an unconfigured job uses between passes.
        var field = typeof(NotificationStatusReconcileJob).GetField(
            "DefaultInterval", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        Assert.NotNull(field);
        Assert.Equal(TimeSpan.FromMinutes(15), (TimeSpan)field!.GetValue(null)!);
    }
}
