namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns a recipient address into a keyed hash that stands in for it everywhere a test send needs
/// to refer to "this address" without storing or logging the address itself — the audit trail and
/// the per-destination rate-limit key both use it.
/// </summary>
public interface IRecipientHasher
{
    /// <summary>False when no hash key is configured outside Development — see <see cref="Hash"/>.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// HMAC-SHA256 of the normalised address, upper-case hex. Null when <see cref="IsAvailable"/>
    /// is false.
    /// </summary>
    string? Hash(string normalisedAddress);
}
