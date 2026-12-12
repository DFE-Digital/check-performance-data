namespace DfE.CheckPerformanceData.Application.Notify;

public enum NotifyChannelPurpose
{
    /// <summary>Confirmations, page-change notices, template tests, the admin test email —
    /// governed by the sending switch and whatever mode is in effect.</summary>
    Delivery,

    /// <summary>The email-template admin area's preview pane. Uses the real client whenever a
    /// key exists, ignoring the switch, because a preview sends nothing.</summary>
    Preview,

    /// <summary>Delivery-status polling. Same reasoning as Preview — reading a status sends
    /// nothing either.</summary>
    Status
}

/// <summary>
/// The Notify client and effective ids for one purpose, resolved fresh from the current runtime
/// state. <see cref="StatusClient"/> is only ever populated for <see cref="NotifyChannelPurpose.Status"/>.
/// </summary>
public sealed record NotifyChannel(
    INotifyEmailClient Client,
    INotifyDeliveryStatusClient? StatusClient,
    bool IsMocked,
    NotifyMockReason? MockReason,
    string? TemplateId,
    string? ReplyToId);

/// <summary>
/// Resolves the effective Notify configuration for the current scope — read once, from the admin
/// settings store merged with the bound configuration, and cached for the rest of the scope so a
/// request or an outbox pass sees one consistent answer throughout. Both hosts share this: a
/// change an admin makes takes effect on the next scope opened anywhere, in either host, with no
/// restart.
/// </summary>
public interface INotifyRuntime
{
    Task<NotifyRuntimeState> GetStateAsync(CancellationToken cancellationToken = default);

    /// <summary>The sending switch as it is now, read again on each call. The rest of the state
    /// stays fixed for the scope.</summary>
    Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default);

    Task<NotifyChannel> GetChannelAsync(
        NotifyChannelPurpose purpose, CancellationToken cancellationToken = default);
}
