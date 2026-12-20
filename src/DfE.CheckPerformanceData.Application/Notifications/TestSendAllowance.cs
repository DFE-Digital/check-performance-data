namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What <see cref="TestSendRateLimits.AcquireAsync"/> found: a refusal, or the attempts it took.</summary>
public sealed record TestSendAllowance(
    TestSendRateLimitRefusal? Refusal, IReadOnlyList<(string Key, RateLimitDecision Decision)> Taken);
