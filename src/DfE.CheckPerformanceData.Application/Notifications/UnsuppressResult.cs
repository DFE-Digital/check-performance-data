namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary><see cref="UnsuppressOutcome"/> plus the address, when known, so a caller can still
/// name it in a banner regardless of which outcome this was.</summary>
public sealed record UnsuppressResult(UnsuppressOutcome Outcome, string? Email);
