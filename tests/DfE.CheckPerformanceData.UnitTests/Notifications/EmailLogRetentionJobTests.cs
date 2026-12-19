using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The email log holds recipient addresses and the full content of every email, so it must not
// grow for ever: this job deletes rows older than the configured retention window.
public class EmailLogRetentionJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 9, 30, 0, TimeSpan.Zero);

    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly FakeTimeProvider _clock = new(Now);

    private static EmailLogRetentionJob NewJob() =>
        new(Substitute.For<IServiceScopeFactory>(), NullLogger<EmailLogRetentionJob>.Instance);

    [Theory]
    [InlineData(90)]
    [InlineData(7)]
    public async Task RunOnce_PurgesRowsOlderThanTheConfiguredNumberOfDays(int days)
    {
        _settings.GetIntAsync(SettingKeys.NotificationsEmailLogRetentionDays).Returns(days);

        await NewJob().RunOnceAsync(_settings, _log, _clock, CancellationToken.None);

        await _log.Received(1).PurgeOlderThanAsync(
            Now.UtcDateTime.AddDays(-days), Arg.Any<CancellationToken>());
    }

    // A zero or negative window would put the cutoff at now or later and empty the whole log.
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RunOnce_WithANonPositiveWindow_PurgesNothing(int days)
    {
        _settings.GetIntAsync(SettingKeys.NotificationsEmailLogRetentionDays).Returns(days);

        await NewJob().RunOnceAsync(_settings, _log, _clock, CancellationToken.None);

        await _log.DidNotReceiveWithAnyArgs().PurgeOlderThanAsync(default, default);
    }

    [Fact]
    public async Task RunOnce_ThroughTheServiceProvider_UsesTheRegisteredServices()
    {
        _settings.GetIntAsync(SettingKeys.NotificationsEmailLogRetentionDays).Returns(30);
        var services = new ServiceCollection()
            .AddSingleton(_settings)
            .AddSingleton(_log)
            .AddSingleton<TimeProvider>(_clock)
            .BuildServiceProvider();

        await NewJob().RunOnceAsync(services, CancellationToken.None);

        await _log.Received(1).PurgeOlderThanAsync(
            Now.UtcDateTime.AddDays(-30), Arg.Any<CancellationToken>());
    }

    // A tick that throws must not end the loop: the next tick still has to run.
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
        var job = new EmailLogRetentionJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref ticks) < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(ticks >= 2, "the loop should run another tick after one throws");
        Assert.True(logger.Errors >= 2);
    }

    [Fact]
    public async Task ExecuteAsync_Cancellation_EndsTheLoop_WithoutLoggingAnError()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ => throw new InvalidOperationException("scope failed"));
        var logger = new ErrorLogger();
        var job = new EmailLogRetentionJob(scopes, logger, TimeSpan.FromHours(1));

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

    private sealed class ErrorLogger : ILogger<EmailLogRetentionJob>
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
}
