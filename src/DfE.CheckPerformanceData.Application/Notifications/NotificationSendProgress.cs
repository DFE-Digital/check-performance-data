namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Where a send is on its way to finishing, in the words both the send history and the statistics
/// dashboard use. Derived from counts rather than stored, so a row a re-queue puts back in flight
/// reads correctly without a write of its own.
/// </summary>
public enum NotificationSendProgress
{
    Queued,
    Sending,
    Finished,
    Stopped
}
