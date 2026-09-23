namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends the module's own emails. Separate from <c>INotifyService</c>, which carries the six
/// transactional journey emails and has a personalisation contract shaped around change requests.
/// </summary>
public interface INotificationMailer
{
    /// <summary>
    /// Sends the double-opt-in link for an open mailing-list signup. Failure is reported rather
    /// than thrown: the subscriber row and the token are already written, so the person can be
    /// re-sent a link, and a Notify outage must not surface as an error page on a public form.
    /// </summary>
    Task<bool> SendListConfirmationAsync(
        string email, string listName, string confirmUrl, CancellationToken cancellationToken = default);
}
