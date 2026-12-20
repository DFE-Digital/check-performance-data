namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What one claim attempt returned: the rows it took, and whether the send-rate budget was the
/// reason it could not take as many as it asked for.
/// </summary>
public sealed record OutboxClaim(IReadOnlyList<ClaimedRecipient> Recipients, bool BudgetExhausted);
