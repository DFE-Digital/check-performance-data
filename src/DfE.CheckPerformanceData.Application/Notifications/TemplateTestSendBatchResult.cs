using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The result of SendToAddressesAsync. Status carries a whole-batch failure (no such version, no
/// identity, or the address list itself was invalid/empty/too long, in which case
/// AddressListError has the message) — TemplateTestSendStatus.Sent means the batch ran and
/// Results holds one entry per address.
/// </summary>
public sealed record TemplateTestSendBatchResult
{
    public required TemplateTestSendStatus Status { get; init; }
    public string? AddressListError { get; init; }
    public IReadOnlyList<TemplateTestRecipientResult> Results { get; init; } = [];
}
