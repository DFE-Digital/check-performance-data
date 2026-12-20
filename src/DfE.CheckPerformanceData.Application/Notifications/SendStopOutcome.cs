namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The outcome of a stop attempt. <paramref name="Stopped"/>, <paramref name="InFlight"/> and
/// <paramref name="AlreadySent"/> are only meaningful when <paramref name="Result"/> is
/// <see cref="SendStopResult.Stopped"/> — every other result changed nothing.
/// </summary>
public sealed record SendStopOutcome(SendStopResult Result, int Stopped, int InFlight, int AlreadySent);
