namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// One follower of a page, as far as a send needs to know: which address it is, whether it is a
/// signed-in account, and when the subscriber row was created (the tie-break for which of two rows
/// on one address keeps the email). <paramref name="Cadence"/> is the subscriber's chosen
/// <see cref="DigestCadence"/>, and <paramref name="PageSubscriptionId"/> is the follow the row came
/// from, so a held change can be tied to it.
/// </summary>
public sealed record AudienceMember(
    Guid SubscriberId, string Email, bool SignedIn, DateTime CreatedAtUtc,
    string Cadence = DigestCadence.Immediate, Guid PageSubscriptionId = default)
{
    /// <summary>True when this person gets page changes in a summary, not at once.</summary>
    public bool IsHeldForDigest => Cadence is DigestCadence.Daily or DigestCadence.Weekly;
}
