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

    private sealed class ListLogger(List<string> sink) : ILogger<SubscriberTokenPurgeJob>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => sink.Add(formatter(state, exception));
    }
}
