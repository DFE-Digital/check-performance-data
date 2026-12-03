using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class WorkerHealthTimeoutTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(10);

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
                entries.Add(RecordedLog.From(logLevel, eventId, state, exception, formatter));
        }
    }

    [Fact]
    public async Task A_readiness_check_that_hangs_is_logged_as_HealthCheckError_and_reported_Unhealthy()
    {
        using var provider = new CapturingProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        services.AddHealthChecks().AddAsyncCheck(
            "queue",
            async cancellationToken =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return HealthCheckResult.Healthy();
            },
            tags: [WorkerHealthExtensions.ReadyTag]);
        services.Configure<WorkerHealthOptions>(options => options.CheckTimeout = ShortTimeout);
        services.ApplyReadinessCheckTimeout();
        await using var container = services.BuildServiceProvider();

        using var request = new CancellationTokenSource(RequestLifetime);
        var report = await container.GetRequiredService<HealthCheckService>().CheckHealthAsync(request.Token);

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.Equal(HealthStatus.Unhealthy, report.Entries["queue"].Status);
        var entry = Assert.Single(provider.Entries, e => e.EventId.Name == "HealthCheckError");
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("HealthCheckName", entry.PropertyNames);
    }

    [Fact]
    public void Both_readiness_registrations_carry_the_configured_timeout()
    {
        var services = new ServiceCollection();
        services.AddWorkerHealthChecks();
        services.Configure<WorkerHealthOptions>(options => options.CheckTimeout = ShortTimeout);
        using var container = services.BuildServiceProvider();

        var registrations = container.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        Assert.Equal(["queue", "rules-readiness"], registrations.Select(r => r.Name).Order());
        Assert.All(registrations, registration => Assert.Equal(ShortTimeout, registration.Timeout));
    }

    [Fact]
    public void The_default_timeout_is_below_the_liveness_probe_timeout()
    {
        var defaults = new WorkerHealthOptions();

        Assert.True(defaults.CheckTimeout < TimeSpan.FromSeconds(5));
        Assert.Empty(ValidationResults(defaults));
    }

    [Theory]
    [InlineData("00:00:00.100")]
    [InlineData("00:00:05")]
    public void A_timeout_outside_the_allowed_range_fails_validation(string timeout)
    {
        var options = new WorkerHealthOptions { CheckTimeout = TimeSpan.Parse(timeout) };

        Assert.NotEmpty(ValidationResults(options));
    }

    private static List<ValidationResult> ValidationResults(
        WorkerHealthOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(
            options, new ValidationContext(options), results, true);
        return results;
    }
}
