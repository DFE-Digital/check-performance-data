using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

// docs/alerts/worker-not-ready.yaml matches this entry: EventId.Name "HealthCheckEnd" and
// HealthStatus "Unhealthy". The framework writes it, so a .NET update could change it.
public sealed class WorkerReadinessLogContractTests
{
    private sealed class CapturingProvider : ILoggerProvider
    {
        public List<RecordedLog> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(List<RecordedLog> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Add(new RecordedLog(logLevel, eventId, formatter(state, exception)));
        }
    }

    [Fact]
    public async Task An_unhealthy_readiness_check_logs_an_error_named_HealthCheckEnd()
    {
        using var provider = new CapturingProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        services.AddHealthChecks().AddCheck(
            "queue",
            () => HealthCheckResult.Unhealthy("Queue store is unreachable."),
            tags: [WorkerHealthExtensions.ReadyTag]);
        await using var container = services.BuildServiceProvider();

        var report = await container.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        var entry = Assert.Single(provider.Entries, e => e.EventId.Name == "HealthCheckEnd");
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("queue", entry.Message);
        Assert.Contains("Unhealthy", entry.Message);
    }
}
