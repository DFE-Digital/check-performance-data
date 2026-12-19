using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Rate-limit rows are deleted once their window has ended. A row is only safe to delete when every
// window that could have written it is over, so the cutoff is the longest configured window.
public class RateLimitPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly IRateLimitPurgeService _purge = Substitute.For<IRateLimitPurgeService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly List<string> _logged = [];

    private RateLimitPurgeJob NewJob() =>
        new(Substitute.For<IServiceScopeFactory>(), new ListLogger(_logged));

    [Fact]
    public async Task RunOnce_WithDefaultSettings_PurgesRowsOlderThanTheLongestWindow()
    {
        await NewJob().RunOnceAsync(_purge, new NotificationAbuseSettings(), _clock, CancellationToken.None);

        await _purge.Received(1).PurgeEndedWindowsAsync(Now.UtcDateTime.AddHours(-24), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenAWindowIsLongerThanADay_UsesThatWindow()
    {
        var settings = new NotificationAbuseSettings { SignupWindow = TimeSpan.FromDays(3) };

        await NewJob().RunOnceAsync(_purge, settings, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeEndedWindowsAsync(Now.UtcDateTime.AddDays(-3), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenTheDailySignupWindowIsTheLongest_UsesThatWindow()
    {
        var settings = new NotificationAbuseSettings { SignupDayWindow = TimeSpan.FromDays(2) };

        await NewJob().RunOnceAsync(_purge, settings, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeEndedWindowsAsync(Now.UtcDateTime.AddDays(-2), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenRowsWereDeleted_LogsHowMany()
    {
        _purge.PurgeEndedWindowsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(12);

        await NewJob().RunOnceAsync(_purge, new NotificationAbuseSettings(), _clock, CancellationToken.None);

        Assert.Contains(_logged, m => m.Contains("12") && m.Contains("rate-limit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunOnce_WhenNothingWasDeleted_LogsNothing()
    {
        _purge.PurgeEndedWindowsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(0);

        await NewJob().RunOnceAsync(_purge, new NotificationAbuseSettings(), _clock, CancellationToken.None);

        Assert.Empty(_logged);
    }

    [Fact]
    public async Task RunOnce_WhenThePurgeFails_TheErrorReachesTheCaller()
    {
        _purge.PurgeEndedWindowsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<int>(_ => throw new InvalidOperationException("database down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NewJob().RunOnceAsync(_purge, new NotificationAbuseSettings(), _clock, CancellationToken.None));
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
        var job = new RateLimitPurgeJob(scopes, logger, TimeSpan.FromMilliseconds(10));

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
        var job = new RateLimitPurgeJob(scopes, logger, TimeSpan.FromHours(1));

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
        var job = new RateLimitPurgeJob(scopes, logger, TimeSpan.FromHours(1));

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

    // Every window that can write a row counts. The cutoff is whichever window is longest, so a
    // row is never deleted while a window that wrote it is still open.
    [Theory]
    [InlineData("test-send", 48)]
    [InlineData("test-send-day", 72)]
    [InlineData("signup", 30)]
    public async Task RunOnce_UsesWhicheverWindowIsLongest(string longest, int hours)
    {
        var shortWindow = TimeSpan.FromMinutes(10);
        var settings = new NotificationAbuseSettings
        {
            SignupWindow = longest == "signup" ? TimeSpan.FromHours(hours) : shortWindow,
            TestSendWindow = longest == "test-send" ? TimeSpan.FromHours(hours) : shortWindow,
            TestSendDayWindow = longest == "test-send-day" ? TimeSpan.FromHours(hours) : shortWindow
        };

        await NewJob().RunOnceAsync(_purge, settings, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeEndedWindowsAsync(Now.UtcDateTime.AddHours(-hours), Arg.Any<CancellationToken>());
    }

    // The fixed one-hour window still counts when every configured window is shorter.
    [Fact]
    public async Task RunOnce_WhenEveryConfiguredWindowIsShorter_UsesTheFixedHour()
    {
        var shortWindow = TimeSpan.FromMinutes(10);
        var settings = new NotificationAbuseSettings
        {
            SignupWindow = shortWindow, SignupDayWindow = shortWindow,
            TestSendWindow = shortWindow, TestSendDayWindow = shortWindow
        };

        await NewJob().RunOnceAsync(_purge, settings, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeEndedWindowsAsync(Now.UtcDateTime.AddHours(-1), Arg.Any<CancellationToken>());
    }

    private sealed class ErrorLogger : ILogger<RateLimitPurgeJob>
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

    private sealed class ListLogger(List<string> sink) : ILogger<RateLimitPurgeJob>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => sink.Add(formatter(state, exception));
    }
}
