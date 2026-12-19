namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What one rate-limit attempt found: whether it was allowed, the count it reached, and the window
/// it was counted against. <see cref="ResetsAtUtc"/> is what lets a refused caller be told exactly
/// when to try again, instead of just "not now".
/// </summary>
public sealed record RateLimitDecision(bool Allowed, int Count, DateTime WindowStartUtc, DateTime ResetsAtUtc);
