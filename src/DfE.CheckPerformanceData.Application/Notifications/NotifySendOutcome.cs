using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What happened to one send. Distinguishes "try again later" from "this will fail identically
/// every time", which is the distinction the outbox needs and the existing Polly pipeline does not
/// make.
/// </summary>
public sealed record NotifySendOutcome
{
    public required bool Succeeded { get; init; }

    /// <summary>Notify's message id, on success.</summary>
    public string? MessageId { get; init; }

    public string? Error { get; init; }

    /// <summary>
    /// False for a 4xx: a malformed request fails the same way however many times it is retried,
    /// so retrying it only delays the moment somebody notices.
    /// </summary>
    public bool Retryable { get; init; }

    /// <summary>True only when Notify answered with a 4xx rejection, so the email certainly did not
    /// go out. False for a 5xx, a timeout or a network error, where it may have.</summary>
    public bool NotSent { get; init; }

    /// <summary>True when Notify refused the API key: a 403, or an auth failure before the call.
    /// No email can go out until somebody fixes the key, so the outbox holds every row rather
    /// than failing this one.</summary>
    public bool KeyRejected { get; init; }

    /// <summary>True when this send was logged by the console fake rather than sent for real —
    /// carried alongside <see cref="Succeeded"/> so a mocked send is never mistaken for a live
    /// delivery by anything reading the outcome.</summary>
    public bool Mocked { get; init; }

    /// <summary>Set alongside <see cref="Mocked"/>: which reason the current mode gives for not
    /// sending for real.</summary>
    public NotifyMockReason? MockReason { get; init; }
}
