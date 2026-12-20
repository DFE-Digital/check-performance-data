using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Old send headers and old subscription events are deleted once a day.
public class NotificationHistoryPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly INotificationHistoryPurgeService _purge = Substitute.For<INotificationHistoryPurgeService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly List<(LogLevel Level, string Message)> _logged = [];

    public NotificationHistoryPurgeJobTests()
    {
        _settings.GetIntAsync(SettingKeys.NotificationsHistoryRetentionDays).Returns(730);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationHistoryPurgeResult(0, 0));
    }

    private Task RunAsync() =>
        new NotificationHistoryPurgeJob(Substitute.For<IServiceScopeFactory>(), new ListLogger(_logged))
            .RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

    [Fact]
    public async Task RunOnce_PurgesTheHistoryOlderThanTheRetentionPeriod()
    {
        await RunAsync();

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-730), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_AtTheMinimumRetention_StillPurges()
    {
        _settings.GetIntAsync(SettingKeys.NotificationsHistoryRetentionDays)
            .Returns(NotificationRetention.HistoryLeastDays);

        await RunAsync();

        await _purge.Received(1).PurgeAsync(
            Now.UtcDateTime.AddDays(-NotificationRetention.HistoryLeastDays), Arg.Any<CancellationToken>());
    }

    // The statistics page reads send headers and subscription events. A shorter period would
    // delete data that a range on that page still shows.
    [Theory]
    [InlineData(399)]
    [InlineData(30)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RunOnce_BelowTheMinimum_SkipsThePurge_AndLogsAWarning(int days)
    {
        _settings.GetIntAsync(SettingKeys.NotificationsHistoryRetentionDays).Returns(days);

        await RunAsync();

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
        var warning = Assert.Single(_logged);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("Notifications:HistoryRetentionDays", warning.Message, StringComparison.Ordinal);
    }

    // Everything the purge deletes is older than any range the statistics page can show, so the
    // page never shows a period whose data is gone.
    [Fact]
    public void TheMinimumRetention_IsLongerThanTheWidestStatisticsRange()
    {
        Assert.True(NotificationRetention.HistoryLeastDays > NotificationStatsWindow.MaxCustomSpanDays);
    }

    [Fact]
    public async Task RunOnce_WhenRowsWereDeleted_LogsHowMany()
    {
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationHistoryPurgeResult(4, 9));

        await RunAsync();

        var info = Assert.Single(_logged);
        Assert.Equal(LogLevel.Information, info.Level);
        Assert.Contains("4 ", info.Message, StringComparison.Ordinal);
        Assert.Contains("9 ", info.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunOnce_WhenNothingWasDeleted_LogsNothing()
    {
        await RunAsync();

        Assert.Empty(_logged);
    }

    [Fact]
    public async Task RunOnce_WhenThePurgeFails_TheErrorReachesTheCaller()
    {
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<NotificationHistoryPurgeResult>(_ => throw new InvalidOperationException("database down"));

        await Assert.ThrowsAsync<InvalidOperationException>(RunAsync);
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
        var job = new NotificationHistoryPurgeJob(scopes, new ListLogger(_logged), TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref ticks) < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(Volatile.Read(ref ticks) >= 2, "the loop should run another tick after one throws");
        lock (_logged) Assert.True(_logged.Count(l => l.Level == LogLevel.Error) >= 2);
    }

    private sealed class ListLogger(List<(LogLevel, string)> sink) : ILogger<NotificationHistoryPurgeJob>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (sink) sink.Add((logLevel, formatter(state, exception)));
        }
    }
}
