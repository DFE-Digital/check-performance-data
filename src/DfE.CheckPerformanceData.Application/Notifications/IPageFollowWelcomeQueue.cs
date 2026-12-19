namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Takes a page-follow welcome off the follow request, so a slow GOV.UK Notify call cannot delay
/// the redirect. A background service sends it with <see cref="IPageFollowWelcomeService"/>.
/// </summary>
public interface IPageFollowWelcomeQueue
{
    /// <summary>
    /// Queues the welcome and returns at once. Never waits on the queue or on Notify. False means
    /// it was not queued (the queue is full or closed); the welcome is optional, so the caller
    /// logs that and carries on.
    /// </summary>
    bool TryEnqueue(PageFollowWelcome welcome);
}
