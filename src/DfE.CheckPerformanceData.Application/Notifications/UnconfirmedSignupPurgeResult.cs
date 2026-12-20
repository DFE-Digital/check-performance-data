namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What one purge removed. Counts only: never an address or a name.</summary>
public sealed record UnconfirmedSignupPurgeResult(int Subscribers, int PendingRequests, int EmailLogRows)
{
    public int Total => Subscribers + PendingRequests + EmailLogRows;
}
