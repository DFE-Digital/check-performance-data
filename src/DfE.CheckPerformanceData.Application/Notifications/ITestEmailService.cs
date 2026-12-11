using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One address's worth of the admin test-email form: a subject and a plain-text body an
/// administrator typed, addressed to one recipient. A multi-address submission calls SendAsync
/// once per address — the rate limits, which decide which addresses are even attempted, are
/// TestSendRateLimits, shared with the template test send.</summary>
public sealed record TestEmailRequest(string To, string Subject, string Body);

public enum TestEmailStatus { Sent, Logged, SendFailed, NoIdentity, InvalidAddress, NotOnGuestList, Suppressed }

public sealed record TestEmailSendResult
{
    public required TestEmailStatus Status { get; init; }
    public string? MaskedRecipient { get; init; }

    /// <summary>Set alongside <see cref="TestEmailStatus.Logged"/>: which reason the current
    /// Notify mode gives for not having sent this for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}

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
}
