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

        await NewJob().RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

        await _purge.Received(1).PurgeAsync(Now.UtcDateTime.AddDays(-days), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_WhenTurnedOff_DeletesNothing()
    {
        Configure(false, 7);

        await NewJob().RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    // A stored value that is out of range must never put the cutoff at now or later.
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(366)]
    public async Task RunOnce_WithAnOutOfRangeNumberOfDays_DeletesNothing(int days)
    {
        Configure(true, days);

        await NewJob().RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

        await _purge.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    [Fact]
    public async Task RunOnce_LogsTheCounts_AndNoAddress()
    {
        Configure(true, 7);
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new UnconfirmedSignupPurgeResult(3, 1, 4));

        await NewJob().RunOnceAsync(_settings, _purge, _clock, CancellationToken.None);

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
}
