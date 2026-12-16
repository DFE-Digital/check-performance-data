
namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One address's outcome from a batch send: <see cref="WasAttempted"/> is true when the
/// send delegate ran and <see cref="Result"/> holds what it returned, or false when a rate limit
/// refused the address before any send was attempted and <see cref="Refusal"/> says which one.
/// </summary>
public sealed record TestSendBatchOutcome<TResult>(string Address, TResult? Result, TestSendRateLimitRefusal? Refusal)
{
    public bool WasAttempted => Refusal is null;
}
