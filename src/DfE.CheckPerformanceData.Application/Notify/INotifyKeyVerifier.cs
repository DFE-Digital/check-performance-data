namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// Checks the effective GOV.UK Notify API key and email template id from the admin settings page,
/// without sending anything. Limited per administrator and audited under EntityType
/// NotifyServiceSettings, Action KeyVerified — never with the key or its hash, since the outcome
/// alone says everything the audit trail needs.
/// </summary>
public interface INotifyKeyVerifier
{
    Task<NotifyVerifyResult> VerifyAsync(string userId, CancellationToken cancellationToken = default);
}
