using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

/// <summary>
/// docs/alerts/worker-not-ready.yaml matches these entries: EventId.Name "HealthCheckEnd" with
/// HealthStatus "Unhealthy", and "HealthCheckError". The framework writes them, so a .NET update
/// could change them.
/// </summary>
public sealed class WorkerReadinessLogContractTests
{
    internal sealed class CapturingProvider : ILoggerProvider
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
                entries.Add(RecordedLog.From(logLevel, eventId, state, exception, formatter));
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
        Assert.Contains("HealthCheckName", entry.PropertyNames);
        Assert.Contains("HealthStatus", entry.PropertyNames);
    }

    [Fact]
    public async Task A_readiness_check_that_throws_logs_an_error_named_HealthCheckError()
    {
        using var provider = new CapturingProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        services.AddHealthChecks().AddCheck(
            "queue",
            new Func<HealthCheckResult>(() => throw new InvalidOperationException("check failed")),
            tags: [WorkerHealthExtensions.ReadyTag]);
        await using var container = services.BuildServiceProvider();

        var report = await container.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        var entry = Assert.Single(provider.Entries, e => e.EventId.Name == "HealthCheckError");
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("HealthCheckName", entry.PropertyNames);
    }
}
