using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The recipient rows of sends that finished before the retention period are deleted once a day.
public class SendRecipientPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly ISendRecipientPurgeService _purge = Substitute.For<ISendRecipientPurgeService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly List<(LogLevel Level, string Message)> _logged = [];

    public SendRecipientPurgeJobTests() =>
        _settings.GetIntAsync(SettingKeys.NotificationsSendRecipientRetentionDays).Returns(400);

    private SendRecipientPurgeJob NewJob() =>
        new(Substitute.For<IServiceScopeFactory>(), new ListLogger(_logged));

    private Task RunAsync() => NewJob().RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

    [Fact]
    public async Task RunOnce_PurgesTheRowsOfSendsThatFinishedBeforeTheRetentionPeriod()
    {
        await RunAsync();

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-400), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_AtTheMinimumRetention_StillPurges()
    {
        _settings.GetIntAsync(SettingKeys.NotificationsSendRecipientRetentionDays)
            .Returns(SendRecipientPurgeJob.MinimumRetentionDays);

        await RunAsync();

        await _purge.Received(1).PurgeAsync(
            Now.UtcDateTime.AddDays(-SendRecipientPurgeJob.MinimumRetentionDays), Arg.Any<CancellationToken>());
    }

    // The delivery status check and "Retry failed emails" need the rows for some days after a send
    // finishes. A value below the minimum, zero or negative would delete them too soon.
    [Theory]
    [InlineData(29)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RunOnce_BelowTheMinimum_SkipsThePurge_AndLogsAWarning(int days)
    {
        _settings.GetIntAsync(SettingKeys.NotificationsSendRecipientRetentionDays).Returns(days);

        await RunAsync();

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
        var warning = Assert.Single(_logged);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("Notifications:SendRecipientRetentionDays", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunOnce_WhenRowsWereDeleted_LogsHowMany()
    {
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(9);

        await RunAsync();

        var info = Assert.Single(_logged);
        Assert.Equal(LogLevel.Information, info.Level);
        Assert.Contains("Deleted 9 ", info.Message, StringComparison.Ordinal);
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
            .Returns<int>(_ => throw new InvalidOperationException("database down"));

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
        var logger = new ListLogger(_logged);
        var job = new SendRecipientPurgeJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref ticks) < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(Volatile.Read(ref ticks) >= 2, "the loop should run another tick after one throws");
        lock (_logged) Assert.True(_logged.Count(l => l.Level == LogLevel.Error) >= 2);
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
        var job = new SendRecipientPurgeJob(scopes, new ListLogger(_logged), TimeSpan.FromHours(1));

        await job.StartAsync(cts.Token);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(job.ExecuteTask.IsCompletedSuccessfully);
        Assert.DoesNotContain(_logged, l => l.Level == LogLevel.Error);
        await job.StopAsync(CancellationToken.None);
    }

    private sealed class ListLogger(List<(LogLevel, string)> sink) : ILogger<SendRecipientPurgeJob>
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
