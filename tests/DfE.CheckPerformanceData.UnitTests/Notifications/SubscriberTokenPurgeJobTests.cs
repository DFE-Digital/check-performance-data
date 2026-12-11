using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Subscriber tokens past their expiry are deleted once a day.
public class SubscriberTokenPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly ISubscriberTokenPurgeService _purge = Substitute.For<ISubscriberTokenPurgeService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly List<string> _logged = [];

    private SubscriberTokenPurgeJob NewJob() =>
        new(Substitute.For<IServiceScopeFactory>(), new ListLogger(_logged));

    [Fact]
    public async Task RunOnce_PurgesTokensThatHadExpiredByNow()
    {
        await NewJob().RunOnceAsync(_purge, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeExpiredAsync(Now.UtcDateTime, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenTokensWereDeleted_LogsHowMany()
    {
        _purge.PurgeExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(9);

        await NewJob().RunOnceAsync(_purge, _clock, CancellationToken.None);

        Assert.Contains(_logged, m => m.Contains('9') && m.Contains("expired", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunOnce_WhenNothingWasDeleted_LogsNothing()
    {
        await NewJob().RunOnceAsync(_purge, _clock, CancellationToken.None);

        Assert.Empty(_logged);
    }

    [Fact]
    public async Task RunOnce_WhenThePurgeFails_TheErrorReachesTheCaller()
    {
        _purge.PurgeExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<int>(_ => throw new InvalidOperationException("database down"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewJob().RunOnceAsync(_purge, _clock, CancellationToken.None));
    }

    // A tick that throws must not end the loop: the error is logged and the next tick still runs.
    [Fact]
    public async Task ExecuteAsync_ATickThatThrows_IsLogged_AndTheNextTickStillRuns()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        var ticks = 0;
        scopes.CreateScope().Returns(_ =>
        {
            Interlocked.Increment(ref ticks);
            throw new InvalidOperationException("scope failed");
        });
        var logger = new ErrorLogger();
        var job = new SubscriberTokenPurgeJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref ticks) < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(Volatile.Read(ref ticks) >= 2, "the loop should run another tick after one throws");
        Assert.True(logger.Errors >= 2);
    }

    // A stop that arrives during a tick ends the loop. It is not logged as a failed tick.
    [Fact]
    public async Task ExecuteAsync_AStopDuringATick_EndsTheLoop_WithoutLoggingAnError()
    {
        using var cts = new CancellationTokenSource();
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var logger = new ErrorLogger();
        var job = new SubscriberTokenPurgeJob(scopes, logger, TimeSpan.FromHours(1));

        await job.StartAsync(cts.Token);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(job.ExecuteTask.IsCompletedSuccessfully);
        Assert.Equal(0, logger.Errors);
        await job.StopAsync(CancellationToken.None);
    }

    // A stop while the loop waits for the next tick ends it cleanly, with no error logged for the stop.
    [Fact]
    public async Task ExecuteAsync_Cancellation_EndsTheLoop_WithoutLoggingAnError()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ => throw new InvalidOperationException("scope failed"));
        var logger = new ErrorLogger();
        var job = new SubscriberTokenPurgeJob(scopes, logger, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        // The first tick throws and is logged, then the loop waits an hour for the next one.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (logger.Errors < 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();

        await job.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(job.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(1, logger.Errors);
    }

    private sealed class ErrorLogger : ILogger<SubscriberTokenPurgeJob>
    {
        private int _errors;
        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Interlocked.Increment(ref _errors);
        }
    }

    private sealed class ListLogger(List<string> sink) : ILogger<SubscriberTokenPurgeJob>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => sink.Add(formatter(state, exception));
    }
}
