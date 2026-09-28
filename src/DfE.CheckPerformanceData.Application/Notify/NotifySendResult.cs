namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// What GOV.UK Notify reported about a single accepted email.
/// </summary>
/// <remarks>
/// Deliberately not the SDK's own <c>EmailNotificationResponse</c>: the Notify package is
/// referenced only by Infrastructure, and returning its type from an Application-layer interface
/// would pull a third-party HTTP client into the layer that is meant to be free of them. The
/// mapping lives at the one place that already talks to the SDK.
/// </remarks>
public sealed record NotifySendResult
{
    /// <summary>Notify's own id for the message. The join key for delivery-status reconciliation.</summary>
    public required string Id { get; init; }

    /// <summary>The <c>clientReference</c> supplied on the send, echoed back. Null when none was sent.</summary>
    public string? Reference { get; init; }

    /// <summary>Notify's rendering of the subject line actually sent. Null if Notify returned no content block.</summary>
    public string? RenderedSubject { get; init; }

    /// <summary>
    /// Notify's rendering of the body actually sent — authoritative, because Notify owns the
    /// Markdown-to-HTML step. Worth storing on an audit rather than re-rendering locally and hoping
    /// the two agree.
    /// </summary>
    public string? RenderedBody { get; init; }

    /// <summary>
    /// Per-placeholder before/after pairs for any key named in <c>sanitiseContentFor</c> that Notify
    /// actually changed. A non-empty value means content reached Notify that it judged unsafe, which
    /// is a signal worth logging even when the send succeeded.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? SanitisedContent { get; init; }

    /// <summary>True when this "send" was logged by the console fake rather than actually handed
    /// to GOV.UK Notify — carried on the result itself so nothing downstream needs a separate,
    /// racy lookup to know whether a message it is about to record was real.</summary>
    public bool IsMocked { get; init; }
}
