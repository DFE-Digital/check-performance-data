using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Rows of people with nothing left to receive go once a day, after the retention period.
public class LapsedSubscriberPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly ILapsedSubscriberPurgeService _purge = Substitute.For<ILapsedSubscriberPurgeService>();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly List<(LogLevel Level, string Message)> _logged = [];

    private Task RunAsync() =>
        new LapsedSubscriberPurgeJob(Substitute.For<IServiceScopeFactory>(), new ListLogger(_logged))
            .RunOnceAsync(_purge, _clock, CancellationToken.None);

    [Fact]
    public async Task RunOnce_PurgesRowsWithNoActivityForTheRetentionPeriod()
    {
        await RunAsync();

        await _purge.Received(1).PurgeAsync(
            Now.UtcDateTime.AddDays(-LapsedSubscriberPurgeJob.RetentionDays), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunOnce_LogsTheCount_WhenItDeletedRows()
    {
        _purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(3);

        await RunAsync();

        Assert.Contains(_logged, l => l.Level == LogLevel.Information && l.Message.Contains("Deleted 3 subscribers"));
    }

    [Fact]
    public async Task RunOnce_LogsNothing_WhenThereWasNothingToDelete()
    {
        await RunAsync();

        Assert.Empty(_logged);
    }

    // The privacy notice states the period, so the two cannot drift apart silently.
    [Fact]
    public void ThePrivacyNotice_StatesTheSamePeriod()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
        var view = File.ReadAllText(Path.Combine(
            repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "Privacy", "Index.cshtml"));

        Assert.Contains($"we delete your details {LapsedSubscriberPurgeJob.RetentionDays} days later", view);
    }

    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private sealed class ListLogger(List<(LogLevel Level, string Message)> sink) : ILogger<LapsedSubscriberPurgeJob>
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
