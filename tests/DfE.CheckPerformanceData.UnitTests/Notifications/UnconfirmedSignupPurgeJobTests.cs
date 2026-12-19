using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Sign-ups nobody confirmed are deleted once they are older than the number of days an admin
// chose, and only while the admin has the deletion turned on.
public class UnconfirmedSignupPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IUnconfirmedSignupPurgeService _purge = Substitute.For<IUnconfirmedSignupPurgeService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly CapturingLogger _logger = new();

    private UnconfirmedSignupPurgeJob NewJob() =>
        new(Substitute.For<IServiceScopeFactory>(), _logger);

    private static readonly TimeSpan Lifetime = new NotificationAbuseSettings().ConfirmationLifetime;

    private void Configure(bool enabled, int days)
    {
        _settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns(enabled);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(days);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(30)]
    public async Task RunOnce_PurgesRequestsOlderThanTheConfiguredDays(int days)
    {
        Configure(true, days);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, Lifetime, CancellationToken.None);

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-days), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenTurnedOff_DeletesNothing()
    {
        Configure(false, 7);

        await NewJob().RunOnceAsync(_settings, _purge, _clock, Lifetime, CancellationToken.None);

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    // A saved value below the confirm link's life would delete a request whose link still works,
    // so it is raised to the minimum.
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1)]
    [InlineData(6)]
    public async Task RunOnce_WithFewerDaysThanTheLinkLife_UsesTheMinimum(int days)
    {
        Configure(true, days);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, Lifetime, CancellationToken.None);

        await _purge.Received(1).PurgeAsync(
            Now.UtcDateTime.AddDays(-NotificationAbuseSettings.ConfirmationLifetimeDays), Arg.Any<CancellationToken>());
    }

    // A stored value that is out of range must never put the cutoff at now or later.
    [Theory]
    [InlineData(366)]
    public async Task RunOnce_WithATooLargeNumberOfDays_DeletesNothing(int days)
    {
        Configure(true, days);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, Lifetime, CancellationToken.None);

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    [Fact]
    public async Task RunOnce_LogsTheCounts_AndNoAddress()
    {
        Configure(true, 7);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(3, 1, 4));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, Lifetime, CancellationToken.None);

        var line = Assert.Single(_logger.Messages);
        Assert.Contains("3", line);
        Assert.Contains("1", line);
        Assert.DoesNotContain("@", line);
    }

    [Fact]
    public async Task RunOnce_ThroughTheServiceProvider_UsesTheRegisteredServices()
    {
        Configure(true, 7);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));
        var services = new ServiceCollection()
            .AddSingleton(_settings)
            .AddSingleton(_purge)
            .AddSingleton<TimeProvider>(_clock)
            .BuildServiceProvider();

        await NewJob().RunOnceAsync(services, CancellationToken.None);

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-7), Arg.Any<CancellationToken>());
    }

    // A configured link life longer than the default raises the shortest wait with it, so the purge
    // never deletes a request whose link still works.
    [Fact]
    public async Task RunOnce_WithALongerConfiguredLinkLife_WaitsAtLeastThatLong()
    {
        Configure(true, 7);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, TimeSpan.FromDays(14), CancellationToken.None);

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-14), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_ThroughTheServiceProvider_ReadsTheConfiguredLinkLife()
    {
        Configure(true, 7);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(0, 0, 0));
        var services = new ServiceCollection()
            .AddSingleton(_settings)
            .AddSingleton(_purge)
            .AddSingleton<TimeProvider>(_clock)
            .Configure<NotificationAbuseSettings>(o => o.ConfirmationLifetime = TimeSpan.FromDays(10))
            .BuildServiceProvider();

        await NewJob().RunOnceAsync(services, CancellationToken.None);

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-10), Arg.Any<CancellationToken>());
    }

    private sealed class CapturingLogger : ILogger<UnconfirmedSignupPurgeJob>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information) Messages.Add(formatter(state, exception));
        }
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
        var job = new UnconfirmedSignupPurgeJob(scopes, logger, TimeSpan.FromMilliseconds(10));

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
        var job = new UnconfirmedSignupPurgeJob(scopes, logger, TimeSpan.FromHours(1));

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

    private sealed class ErrorLogger : ILogger<UnconfirmedSignupPurgeJob>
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
