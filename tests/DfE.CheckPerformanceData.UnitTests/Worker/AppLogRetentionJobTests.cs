using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class AppLogRetentionJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private readonly IAppLogRepository _repository = Substitute.For<IAppLogRepository>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly FakeTimeProvider _time = new(Now);

    public AppLogRetentionJobTests()
    {
        _settings.GetIntAsync(SettingKeys.AppLogsRetentionDays).Returns(14);
    }

    private static AppLogRetentionJob CreateSut(TimeProvider time) => new(
        Substitute.For<IServiceScopeFactory>(),
        NullLogger<AppLogRetentionJob>.Instance,
        timeProvider: time);

    private Task Run(AppLogRetentionOptions options) =>
        CreateSut(_time).RunOnceAsync(_settings, _repository, options, CancellationToken.None);

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(60, 60)]
    [InlineData(1440, 1440)]
    [InlineData(1441, 1440)]
    [InlineData(100_000, 1440)]
    public async Task ResolveIntervalAsync_AppliesTheLimitToTheSetting(int configured, int expectedMinutes)
    {
        _settings.GetIntAsync(SettingKeys.AppLogsRetentionIntervalMinutes).Returns(configured);

        var interval = await AppLogRetentionJob.ResolveIntervalAsync(_settings);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), interval);
    }

    [Fact]
    public async Task ShortBatch_StopsTheRun()
    {
        var options = new AppLogRetentionOptions { BatchSize = 100, MaxBatchesPerRun = 10 };
        _repository.DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>())
            .Returns(100, 100, 40);

        await Run(options);

        await _repository.Received(3).DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FullBatches_StopAtMaxBatchesPerRun()
    {
        var options = new AppLogRetentionOptions { BatchSize = 100, MaxBatchesPerRun = 4 };
        _repository.DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>()).Returns(100);

        await Run(options);

        await _repository.Received(4).DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NothingToDelete_RunsOneBatch()
    {
        var options = new AppLogRetentionOptions { BatchSize = 100, MaxBatchesPerRun = 4 };
        _repository.DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>()).Returns(0);

        await Run(options);

        await _repository.Received(1).DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(14, 14)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1000, 90)]
    public async Task TheCutoff_IsTheClampedDaysBeforeNow_AndIsTheSameForEveryBatch(int configured, int expectedDays)
    {
        _settings.GetIntAsync(SettingKeys.AppLogsRetentionDays).Returns(configured);
        var options = new AppLogRetentionOptions { BatchSize = 100, MaxBatchesPerRun = 3 };
        _repository.DeleteOlderThanAsync(Arg.Any<DateTime>(), 100, Arg.Any<CancellationToken>()).Returns(100);

        await Run(options);

        var expected = Now.UtcDateTime.AddDays(-expectedDays);
        await _repository.Received(3).DeleteOlderThanAsync(expected, 100, Arg.Any<CancellationToken>());
    }
}
