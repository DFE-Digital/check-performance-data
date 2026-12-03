namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends the "you are now following this page" email to a signed-in person. The caller asks only
/// after a follow was newly created, so a repeat follow sends nothing.
/// </summary>
public interface IPageFollowWelcomeService
{
    /// <summary>
    /// Sends the welcome email. Does nothing when the address is suppressed or the page has gone.
    /// Never throws: a failed send is logged, and the follow stays.
    /// </summary>
    Task SendAsync(string userSub, Guid pageNodeId, CancellationToken cancellationToken = default);
}
