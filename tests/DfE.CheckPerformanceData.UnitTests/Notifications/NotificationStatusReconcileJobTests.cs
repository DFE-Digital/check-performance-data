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
        var secondPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reconciler.ReconcileDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var thisCall = Interlocked.Increment(ref calls);
                if (thisCall == 1) throw new InvalidOperationException("simulated failure");
                secondPass.TrySetResult();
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

        // The second pass signals; the timeout only stops a broken loop from hanging the run.
        await secondPass.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(calls >= 2, "the loop should keep running after one pass throws");
    }

    [Fact]
    public async Task WithNoIntervalOverride_RunsOnePassAtStart_ThenWaitsForTheNextTick()
    {
        var reconciler = Substitute.For<IDeliveryStatusReconciler>();
        var calls = 0;
        var firstPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reconciler.ReconcileDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                Interlocked.Increment(ref calls);
                firstPass.TrySetResult();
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
        await firstPass.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // A second pass would follow at once if the loop did not wait. Give it a moment to show.
        await Task.Delay(300);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(1, calls);
    }

    [Fact]
    public void TheDefaultInterval_IsFifteenMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), NotificationStatusReconcileJob.DefaultInterval);
    }
}
