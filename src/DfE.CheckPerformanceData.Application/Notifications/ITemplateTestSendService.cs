using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Sends a test of one email template version to an administrator or to an address they type,
/// entirely from sample data — never a real subscriber's details — behind per-user, per-destination
/// and per-environment limits, with every attempt that passes those limits audited by a keyed hash
/// of the recipient rather than the address itself.
/// </summary>
public interface ITemplateTestSendService
{
    Task<TemplateTestSendContext?> GetContextAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default);

    Task<TemplateTestSendResult> SendToSelfAsync(
        Guid templateId, int versionId, TemplateTestSender sender, CancellationToken cancellationToken = default);

    Task<TemplateTestSendBatchResult> SendToAddressesAsync(
        Guid templateId, int versionId, TemplateTestSender sender, string? raw,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TemplateTestSendRecord>> RecentAsync(
        Guid templateId, int take = 50, CancellationToken cancellationToken = default);
}
