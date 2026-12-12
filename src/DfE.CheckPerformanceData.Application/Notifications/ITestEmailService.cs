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

/// <summary>The outcome of a multi-address submission. When any field fails validation the
/// matching error is set, nothing was sent and no limiter slot was spent; otherwise
/// <see cref="Outcomes"/> holds one entry per address, in order, each either sent through the
/// mailer or refused by a rate limit.</summary>
public sealed record TestEmailBatchResult
{
    public string? ToError { get; init; }
    public string? SubjectError { get; init; }
    public string? BodyError { get; init; }
    public IReadOnlyList<TestSendBatchOutcome<TestEmailSendResult>> Outcomes { get; init; } = [];

    public bool IsValid => ToError is null && SubjectError is null && BodyError is null;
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

    /// <summary>The admin test-email form's whole send: validates the recipient list, subject and
    /// body, then sends to each address under the shared test-send rate limits. Callers use this,
    /// not <see cref="SendAsync"/>, so no path sends without the limits.</summary>
    Task<TestEmailBatchResult> SendToAddressesAsync(
        string? to, string? subject, string? body, TemplateTestSender sender,
        CancellationToken cancellationToken = default);
}
