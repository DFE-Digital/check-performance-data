namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a publish-and-notify request did. <see cref="QueuedCount"/> is the number of people the
/// service queued the page change for. It is 0 unless <see cref="Result"/> is
/// <see cref="PublishAndNotifyResult.Published"/>.
/// </summary>
public readonly record struct PublishAndNotifyOutcome(PublishAndNotifyResult Result, int QueuedCount = 0)
{
    public static implicit operator PublishAndNotifyOutcome(PublishAndNotifyResult result) => new(result);
}
