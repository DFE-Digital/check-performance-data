using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The summary job asks the gatherer to queue whatever is due, every few minutes. A bad pass is
// logged and the next one still runs: held changes must never be dropped by a crashed loop.
public class NotificationDigestJobTests
{
    private sealed class ErrorLogger : ILogger<NotificationDigestJob>
    {
        public int Errors;
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Interlocked.Increment(ref Errors);
            lock (Messages) Messages.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    [Fact]
    public void Interval_IsFiveMinutes() =>
        Assert.Equal(TimeSpan.FromMinutes(5), NotificationDigestJob.DefaultInterval);

    [Fact]
    public async Task RunOnce_AsksTheGathererToRunBothCadences()
    {
        var gatherer = Substitute.For<INotificationDigestGatherer>();
        IReadOnlyList<DigestGatherResult> results = [new(DigestCadence.Daily, DigestGatherStatus.NoItems)];
        gatherer.RunAsync(Arg.Any<CancellationToken>()).Returns(results);
        var services = new ServiceCollection().AddSingleton(gatherer).BuildServiceProvider();

        var actual = await NotificationDigestJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Same(results, actual);
        await gatherer.Received(1).RunAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_AFailingPass_DoesNotStopTheLoop()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        var passes = 0;
        var thirdPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scopes.CreateScope().Returns(_ =>
        {
            // The third pass starts only after the first two failed and were logged.
            if (Interlocked.Increment(ref passes) >= 3) thirdPass.TrySetResult();
            throw new InvalidOperationException("database down");
        });
        var logger = new ErrorLogger();
        var job = new NotificationDigestJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        await thirdPass.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(Volatile.Read(ref passes) >= 2, "the loop should run another pass after one fails");
        Assert.True(logger.Errors >= 2);
    }

    // A cancellation that is not the host stopping (a timed-out call, say) is a failed pass: it is
    // logged as an error and the loop goes on. Only a stop request ends the loop. The "when" filter
    // on the catch is what tells the two apart.
    [Fact]
    public async Task ExecuteAsync_ACancellationThatIsNotAStop_IsLoggedAndTheLoopContinues()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        var passes = 0;
        var secondPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scopes.CreateScope().Returns(_ =>
        {
            if (Interlocked.Increment(ref passes) >= 2) secondPass.TrySetResult();
            throw new TaskCanceledException("a call timed out");
        });
        var logger = new ErrorLogger();
        var job = new NotificationDigestJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        await secondPass.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(logger.Errors >= 1, "a cancellation that is not a stop should be logged as a failed pass");
    }

    [Fact]
    public async Task ExecuteAsync_AStopDuringAPass_EndsTheLoop_WithoutLoggingAnError()
    {
        using var cts = new CancellationTokenSource();
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var logger = new ErrorLogger();
        var job = new NotificationDigestJob(scopes, logger, TimeSpan.FromHours(1));

        await job.StartAsync(cts.Token);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(0, logger.Errors);
    }

    [Fact]
    public async Task RunOnce_LogsWhatWasQueued_AndWarnsWhenTheTemplateIsNotLive()
    {
        var gatherer = Substitute.For<INotificationDigestGatherer>();
        var sendId = Guid.NewGuid();
        gatherer.RunAsync(Arg.Any<CancellationToken>()).Returns(new List<DigestGatherResult>
        {
            new(DigestCadence.Daily, DigestGatherStatus.Queued, sendId, 3, 5),
            new(DigestCadence.Weekly, DigestGatherStatus.TemplateNotLive)
        });
        var scopes = new ServiceCollection().AddSingleton(gatherer).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        var logger = new ErrorLogger();
        var job = new NotificationDigestJob(scopes, logger, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (logger.Messages.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Messages, m => m.StartsWith("Information") && m.Contains(sendId.ToString())
            && m.Contains("3") && m.Contains("5"));
        Assert.Contains(logger.Messages, m => m.StartsWith("Warning") && m.Contains("Weekly"));
    }

    [Fact]
    public async Task RunOnce_LogsAFailedCadenceAsAnError_AndStillLogsTheOther()
    {
        var gatherer = Substitute.For<INotificationDigestGatherer>();
        var sendId = Guid.NewGuid();
        gatherer.RunAsync(Arg.Any<CancellationToken>()).Returns(new List<DigestGatherResult>
        {
            new(DigestCadence.Daily, DigestGatherStatus.Failed, Error: new InvalidOperationException("boom")),
            new(DigestCadence.Weekly, DigestGatherStatus.Queued, sendId, 1, 1)
        });
        var scopes = new ServiceCollection().AddSingleton(gatherer).BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
        var logger = new ErrorLogger();
        var job = new NotificationDigestJob(scopes, logger, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (logger.Messages.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(1, logger.Errors);
        Assert.Contains(logger.Messages, m => m.StartsWith("Error") && m.Contains("Daily"));
        Assert.Contains(logger.Messages, m => m.StartsWith("Information") && m.Contains(sendId.ToString()));
    }
}
