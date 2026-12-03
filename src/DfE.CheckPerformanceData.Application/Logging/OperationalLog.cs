using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.Logging;

/// <summary>
/// The named events that production alerts match (docs/runbook.md). Operational events are in the
/// 5000s; security events are in the 4000s (<see cref="AccessRefusalLog"/>). The messages carry
/// ids, queue names and counts only.
/// </summary>
public static class OperationalLog
{
    public static readonly EventId ProcessingFailed = new(5001, "MessageProcessingFailed");
    public static readonly EventId DeadLettered = new(5002, "MessageDeadLettered");
    public static readonly EventId BacklogSustained = new(5003, "QueueBacklogSustained");

    public static void MessageProcessingFailed(
        this ILogger logger, Exception exception, Guid messageId, string queue, int attempt) =>
        logger.LogError(ProcessingFailed, exception,
            "Failed to process message {MessageId} on {Queue} (attempt {Attempt})",
            messageId, queue, attempt);

    public static void MessageDeadLettered(
        this ILogger logger, Guid messageId, string queue, int attempts, string failureType) =>
        logger.LogError(DeadLettered,
            "Dead-lettered: message {MessageId} on {Queue} after {Attempts} attempts ({FailureType})",
            messageId, queue, attempts, failureType);

    public static void QueueBacklogSustained(
        this ILogger logger, string queue, int depth, int depthThreshold, TimeSpan duration) =>
        logger.LogWarning(BacklogSustained,
            "Queue backlog: {Queue} has held more than {DepthThreshold} messages for {SustainedMinutes} minutes (depth now {Depth})",
            queue, depthThreshold, (int)duration.TotalMinutes, depth);
}
