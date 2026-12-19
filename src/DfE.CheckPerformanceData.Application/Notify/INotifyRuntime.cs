namespace DfE.CheckPerformanceData.Application.Notify;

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

    /// <summary>The state worked out again from the settings as they are now, replacing the one this
    /// scope holds, so the channels it gives next use the current key. One settings read. A long
    /// pass calls it before each email, so a key replaced or removed meanwhile applies to the next
    /// one.</summary>
    Task<NotifyRuntimeState> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>The sending switch as it is now, read again on each call. The rest of the state
    /// stays fixed for the scope.</summary>
    Task<bool> IsSendingEnabledAsync(CancellationToken cancellationToken = default);

    Task<NotifyChannel> GetChannelAsync(
        NotifyChannelPurpose purpose, CancellationToken cancellationToken = default);
}
