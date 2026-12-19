namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>Why the effective Notify configuration isn't ready to send for real.</summary>
public enum NotifyMode
{
    /// <summary>Sending is on, a key and a template id are both available, and the link base is
    /// a usable absolute address. Direct sends go through Notify; the outbox drains.</summary>
    Live,

    /// <summary>The admin sending switch is off. Takes precedence over every other reason.</summary>
    SendingOff,

    /// <summary>Sending is on, but there is no usable API key from any source.</summary>
    NoKey,

    /// <summary>An admin key is stored but cannot be decrypted, and configuration offers no
    /// usable fallback.</summary>
    KeyUnreadable,

    /// <summary>A usable key exists, but no effective email template id does.</summary>
    NoTemplate,

    /// <summary>A key and a template id are both usable, but this environment's configured link
    /// base is not an absolute http(s) address, so a built link would be dead on arrival.</summary>
    NoLinkBase
}
