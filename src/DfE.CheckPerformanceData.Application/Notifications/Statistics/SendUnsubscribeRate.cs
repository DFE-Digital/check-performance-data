namespace DfE.CheckPerformanceData.Application.Notifications.Statistics;

public sealed record SendUnsubscribeRate(
    Guid SendId, DateTime CreatedAtUtc, string Subject, int Recipients, int Unsubscribed, bool WindowOpen)
{
    public double RatePercent => Recipients == 0 ? 0d : 100d * Unsubscribed / Recipients;
}
