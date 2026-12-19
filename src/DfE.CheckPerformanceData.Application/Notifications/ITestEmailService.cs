using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends a plain test email typed into the admin area straight through <see cref="INotificationMailer"/>,
/// the same interactive, immediate-answer choice <c>TemplateTestSendService</c> makes for template
/// tests. Never writes a NotificationSend row — invisible to delivery-status reconciliation and the
/// statistics dashboard by construction, because this is not a send to a subscriber.
/// </summary>
public interface ITestEmailService
{
    Task<TestEmailSendResult> SendAsync(
        TestEmailRequest request, TemplateTestSender sender, CancellationToken cancellationToken = default);

    /// <summary>The admin test-email form's whole send: validates the recipient list, subject and
    /// body, then sends to each address under the shared test-send rate limits. Callers use this,
    /// not <see cref="SendAsync"/>, so no path sends without the limits.</summary>
    Task<TestEmailBatchResult> SendToAddressesAsync(
        string? to, string? subject, string? body, TemplateTestSender sender,
        CancellationToken cancellationToken = default);
}
