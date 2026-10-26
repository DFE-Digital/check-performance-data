using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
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
}
