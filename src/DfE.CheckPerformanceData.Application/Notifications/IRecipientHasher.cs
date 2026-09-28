namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns a recipient address into a keyed hash that stands in for it everywhere a test send needs
/// to refer to "this address" without storing or logging the address itself — the audit trail and
/// the per-destination rate-limit key both use it. The key is generated and stored automatically
/// (see RecipientHashKeyStore), so hashing is always available — there is no configuration step.
/// </summary>
public interface IRecipientHasher
{
    /// <summary>HMAC-SHA256 of the normalised address, upper-case hex.</summary>
    Task<string> HashAsync(string normalisedAddress, CancellationToken cancellationToken = default);
}
