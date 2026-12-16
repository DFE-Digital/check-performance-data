namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Takes a sign-up confirmation email off the request. The open sign-up form must take the same
/// time for an address the service knows and for a new one. A known address gets no email, so the
/// request must not wait for GOV.UK Notify for a new one either.
/// </summary>
public interface ISignupConfirmationQueue
{
    /// <summary>
    /// Queues the email and returns at once. Never waits on the queue or on Notify. False means the
    /// email was not queued (the queue is full or closed); the caller logs that and carries on.
    /// </summary>
    bool TryEnqueue(SignupConfirmationEmail email);
}
