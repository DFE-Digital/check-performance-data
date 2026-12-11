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

    private sealed class ListLogger(List<string> sink) : ILogger<RateLimitPurgeJob>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => sink.Add(formatter(state, exception));
    }
}
