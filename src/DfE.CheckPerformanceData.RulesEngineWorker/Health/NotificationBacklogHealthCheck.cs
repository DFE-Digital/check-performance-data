using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Health;

/// <summary>
/// Reports whether the notification outbox keeps up. The data always holds how many emails wait
/// (<c>pendingCount</c>), how long the oldest has waited (<c>oldestPendingAgeMinutes</c>), and
/// whether sending is held or paused. The check is Degraded, never Unhealthy, when an email has
/// waited longer than <see cref="StalledAfter"/>, when sending is held with emails waiting, or
/// while the outbox is paused after Notify failures. A held or paused outbox is not a broken
/// worker, so the readiness probe still answers 200 and the worker stays in service.
/// <para>
/// A Degraded result also writes one structured warning, at most once each
/// <see cref="NotificationBacklogWarnings.Interval"/>, so the log alerting sees a backlog without
/// someone having to open the admin page. The data and the warning hold counts and times only.
/// </para>
/// </summary>
public sealed class NotificationBacklogHealthCheck(
    PortalDbContext dbContext,
    INotifyRuntime notifyRuntime,
    NotificationBacklogWarnings warnings,
    ILogger<NotificationBacklogHealthCheck> logger,
    TimeProvider? clock = null) : IHealthCheck
{
    /// <summary>How long an email can wait before the outbox counts as stalled.</summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromMinutes(30);

    /// <summary>The name this check is registered under.</summary>
    public const string CheckName = "notification-backlog";

    private const string FrameworkSource =
        "Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService";

    /// <summary>
    /// True for the Warning the framework writes each time it probes this check and finds it
    /// Degraded. A held outbox is Degraded on every probe, so those warnings come every few seconds,
    /// outside the throttle above. The worker's log setup drops them; the throttled warning from
    /// the check itself stays.
    /// </summary>
    public static bool IsFrameworkProbeWarning(Serilog.Events.LogEvent logEvent) =>
        logEvent.Level == Serilog.Events.LogEventLevel.Warning
        && logEvent.Properties.TryGetValue("SourceContext", out var source)
        && source is Serilog.Events.ScalarValue { Value: FrameworkSource }
        && logEvent.Properties.TryGetValue("HealthCheckName", out var name)
        && name is Serilog.Events.ScalarValue { Value: CheckName };

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        // One aggregate: the count and the oldest time are read in the same statement, so they
        // always agree, and an empty outbox gives a null oldest time rather than an error.
        var backlog = await OutboxBacklog.Waiting(dbContext.NotificationSendRecipients)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Oldest = g.Min(r => (DateTime?)r.CreatedAtUtc) })
            .SingleOrDefaultAsync(cancellationToken);
        var pendingCount = backlog?.Count ?? 0;
        var oldestAge = backlog?.Oldest is { } oldest ? now - oldest : TimeSpan.Zero;

        var pausedUntil = await dbContext.NotifyServiceSettings
            .Where(s => s.OutboxPausedUntilUtc != null && s.OutboxPausedUntilUtc > now)
            .Select(s => s.OutboxPausedUntilUtc)
            .FirstOrDefaultAsync(cancellationToken);
        var paused = pausedUntil is not null;
        var held = (await notifyRuntime.GetStateAsync(cancellationToken)).Outbox == OutboxBehaviour.Hold;

        var data = new Dictionary<string, object>
        {
            ["pendingCount"] = pendingCount,
            ["oldestPendingAgeMinutes"] = (int)Math.Round(oldestAge.TotalMinutes),
            ["held"] = held,
            ["paused"] = paused,
        };

        var stalled = pendingCount > 0 && oldestAge > StalledAfter;
        var heldWithWork = held && pendingCount > 0;
        if (!stalled && !heldWithWork && !paused)
        {
            return HealthCheckResult.Healthy("The notification outbox is keeping up.", data);
        }

        if (warnings.ShouldWarn(now))
        {
            logger.LogWarning(
                "Notification outbox is behind: {PendingCount} emails waiting, the oldest for {OldestPendingAgeMinutes} minutes. Held {OutboxHeld}, paused until {OutboxPausedUntilUtc}",
                pendingCount, data["oldestPendingAgeMinutes"], held, pausedUntil);
        }

        return HealthCheckResult.Degraded("The notification outbox is not keeping up.", data: data);
    }
}
