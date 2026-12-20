using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The worker's health report says when the notification outbox is falling behind: emails waiting
/// too long, sending held with emails waiting, or a pause after Notify failures. It reports
/// Degraded, never Unhealthy, so a paused outbox does not take the worker out of service, and it
/// logs a warning that the alerting can pick up.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationBacklogHealthCheckTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly DateTime _now = DateTime.UtcNow;

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync(
            "TRUNCATE notification_send_recipients, notification_sends RESTART IDENTITY CASCADE");
        await ClearPauseAsync();
    }

    public Task DisposeAsync() => ClearPauseAsync();

    private async Task ClearPauseAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
    }

    private static INotifyRuntime Runtime(OutboxBehaviour outbox)
    {
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: outbox == OutboxBehaviour.Hold ? NotifyMode.SendingOff : NotifyMode.Live,
            KeySource: ValueSource.None, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: outbox != OutboxBehaviour.Hold,
            ServiceLabel: NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Mock,
            Outbox: outbox));
        return runtime;
    }

    private async Task<HealthCheckResult> CheckAsync(
        OutboxBehaviour outbox = OutboxBehaviour.Send, NotificationBacklogWarnings? warnings = null,
        CapturingLogger? logger = null)
    {
        await using var ctx = fixture.CreateContext();
        var check = new NotificationBacklogHealthCheck(
            ctx, Runtime(outbox), warnings ?? new NotificationBacklogWarnings(), logger ?? new CapturingLogger(),
            new SteppableTimeProvider(new DateTimeOffset(_now, TimeSpan.Zero)));
        return await check.CheckHealthAsync(new HealthCheckContext());
    }

    private async Task WaitingEmailAsync(DateTime createdAt, string status = "Pending", bool cancelled = false)
    {
        await using var ctx = fixture.CreateContext();
        var sendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", Subject = "s", CreatedAtUtc = createdAt, RecipientCount = 1,
            CancelledAtUtc = cancelled ? createdAt : null
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, Status = status, CreatedAtUtc = createdAt
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task NothingWaiting_IsHealthy()
    {
        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(0, result.Data["pendingCount"]);
    }

    [Fact]
    public async Task EmailsWaitingAShortTime_AreHealthy()
    {
        await WaitingEmailAsync(_now.AddMinutes(-5));

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(1, result.Data["pendingCount"]);
    }

    [Fact]
    public async Task AnEmailWaitingTooLong_IsDegraded_WithTheCountAndTheOldestAge()
    {
        await WaitingEmailAsync(_now.AddHours(-2));
        await WaitingEmailAsync(_now.AddMinutes(-1), status: "Sending");
        var logger = new CapturingLogger();

        var result = await CheckAsync(logger: logger);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(2, result.Data["pendingCount"]);
        Assert.Equal(120, result.Data["oldestPendingAgeMinutes"]);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task AStoppedSend_IsNotABacklog()
    {
        await WaitingEmailAsync(_now.AddHours(-2), cancelled: true);

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(0, result.Data["pendingCount"]);
    }

    [Fact]
    public async Task SendingHeld_WithEmailsWaiting_IsDegraded()
    {
        await WaitingEmailAsync(_now.AddMinutes(-1));

        var result = await CheckAsync(OutboxBehaviour.Hold);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(true, result.Data["held"]);
    }

    [Fact]
    public async Task SendingHeld_WithNothingWaiting_IsHealthy()
    {
        var result = await CheckAsync(OutboxBehaviour.Hold);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task APausedOutbox_IsDegraded()
    {
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, _now.AddMinutes(10)));
        }

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(true, result.Data["paused"]);
    }

    [Fact]
    public async Task APauseThatHasEnded_IsHealthy()
    {
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, _now.AddMinutes(-10)));
        }

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(false, result.Data["paused"]);
    }

    // The readiness probe runs every few seconds. One warning per quarter hour is enough to alert
    // on without flooding the log.
    [Fact]
    public async Task RepeatedProbes_WarnOncePerInterval()
    {
        await WaitingEmailAsync(_now.AddHours(-2));
        var warnings = new NotificationBacklogWarnings();
        var logger = new CapturingLogger();

        await CheckAsync(warnings: warnings, logger: logger);
        await CheckAsync(warnings: warnings, logger: logger);

        Assert.Single(logger.Warnings);
        Assert.True(warnings.ShouldWarn(_now.Add(NotificationBacklogWarnings.Interval)));
    }

    private sealed class CapturingLogger : ILogger<NotificationBacklogHealthCheck>
    {
        private readonly List<string> _warnings = [];
        public IReadOnlyList<string> Warnings
        {
            get { lock (_warnings) return [.. _warnings]; }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning) return;
            lock (_warnings) _warnings.Add(formatter(state, exception));
        }
    }
    // The health check service writes its own Warning on every probe of a Degraded check, outside
    // the throttle above. The worker drops that one event for this check, and keeps every other.
    private static Serilog.Events.LogEvent FrameworkEvent(string source, string checkName, Serilog.Events.LogEventLevel level) =>
        new(DateTimeOffset.UtcNow, level, null,
            new Serilog.Events.MessageTemplate("Health check {HealthCheckName} completed", []),
            [
                new Serilog.Events.LogEventProperty("SourceContext", new Serilog.Events.ScalarValue(source)),
                new Serilog.Events.LogEventProperty("HealthCheckName", new Serilog.Events.ScalarValue(checkName))
            ]);

    private const string FrameworkSource = "Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService";

    [Fact]
    public void TheFrameworksPerProbeWarning_ForThisCheck_IsFilteredOut()
    {
        var logEvent = FrameworkEvent(FrameworkSource, "notification-backlog", Serilog.Events.LogEventLevel.Warning);

        Assert.True(NotificationBacklogHealthCheck.IsFrameworkProbeWarning(logEvent));
    }

    [Theory]
    [InlineData(FrameworkSource, "queue", Serilog.Events.LogEventLevel.Warning)]
    [InlineData(FrameworkSource, "notification-backlog", Serilog.Events.LogEventLevel.Error)]
    [InlineData(FrameworkSource, "notification-backlog", Serilog.Events.LogEventLevel.Information)]
    [InlineData("Some.Other.Source", "notification-backlog", Serilog.Events.LogEventLevel.Warning)]
    public void EveryOtherEvent_IsKept(string source, string checkName, Serilog.Events.LogEventLevel level)
    {
        Assert.False(NotificationBacklogHealthCheck.IsFrameworkProbeWarning(FrameworkEvent(source, checkName, level)));
    }
}
