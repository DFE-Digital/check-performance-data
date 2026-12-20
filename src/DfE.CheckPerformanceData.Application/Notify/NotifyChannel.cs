namespace DfE.CheckPerformanceData.Application.Notify;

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
