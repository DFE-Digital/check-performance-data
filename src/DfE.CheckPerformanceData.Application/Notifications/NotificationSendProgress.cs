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

public static class NotificationSendProgresses
{
    /// <summary>
    /// A stopped send always reads Stopped, whatever is still in flight. Otherwise: nothing left
    /// waiting or being sent is Finished, nothing yet attempted is Queued, and anything in between
    /// is Sending. <paramref name="heldWaiting"/> counts changes held for a summary that no summary
    /// has taken yet. They are still waiting, so a send of only those is Queued, not Finished.
    /// </summary>
    public static NotificationSendProgress Derive(
        DateTime? cancelledAtUtc, int waiting, int inFlight, int processed, int heldWaiting = 0)
    {
        if (cancelledAtUtc is not null) return NotificationSendProgress.Stopped;
        if (waiting + inFlight + heldWaiting == 0) return NotificationSendProgress.Finished;
        if (processed == 0 && inFlight == 0) return NotificationSendProgress.Queued;
        return NotificationSendProgress.Sending;
    }

    /// <summary>A send may be stopped only while it has not already been stopped and there is still
    /// something waiting or in flight to stop. A held change that no summary has taken yet can
    /// still be stopped.</summary>
    public static bool CanBeStopped(DateTime? cancelledAtUtc, int waiting, int inFlight, int heldWaiting = 0) =>
        cancelledAtUtc is null && waiting + inFlight + heldWaiting > 0;

    public static string Label(NotificationSendProgress progress) => progress switch
    {
        NotificationSendProgress.Queued => "Queued",
        NotificationSendProgress.Sending => "Sending",
        NotificationSendProgress.Finished => "Finished",
        NotificationSendProgress.Stopped => "Stopped",
        _ => progress.ToString()
    };

    public static string TagModifier(NotificationSendProgress progress) => progress switch
    {
        NotificationSendProgress.Queued => "govuk-tag--grey",
        NotificationSendProgress.Sending => "govuk-tag--light-blue",
        NotificationSendProgress.Finished => "govuk-tag--green",
        NotificationSendProgress.Stopped => "govuk-tag--orange",
        _ => "govuk-tag--grey"
    };
}
