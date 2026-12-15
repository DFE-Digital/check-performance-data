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

/// <summary>
/// Collapses an audience to one row per address. Two DfE Sign-in accounts can share a mailbox — the
/// partial unique indexes on <c>subscribers</c> allow it deliberately — and a send must put one
/// email in that mailbox, not one per row that happens to point at it.
/// </summary>
public static class AudienceDedupe
{
    /// <summary>
    /// Picks one member per address. First, the cadence of the address: a summary when any member
    /// on it chose one, and Daily before Weekly, because a person who asked for less email must not
    /// get more. Then, among the members with that cadence, the signed-in row when there is a
    /// choice, then the earliest created, then the lowest id, so the result is deterministic when
    /// both were created together. The kept member owns the cadence, so a change held for it waits
    /// for the summary that cadence names. Everything else on that address comes back as a
    /// duplicate, so the caller can record it.
    /// </summary>
    public static (IReadOnlyList<AudienceMember> Keep, IReadOnlyList<AudienceMember> Duplicates) Dedupe(
        IEnumerable<AudienceMember> members)
    {
        var keep = new List<AudienceMember>();
        var duplicates = new List<AudienceMember>();

        foreach (var group in members.GroupBy(m => m.Email, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderBy(m => CadenceRank(m.Cadence))
                .ThenByDescending(m => m.SignedIn)
                .ThenBy(m => m.CreatedAtUtc)
                .ThenBy(m => m.SubscriberId)
                .ToList();

            keep.Add(ordered[0]);
            duplicates.AddRange(ordered.Skip(1));
        }

        return (keep, duplicates);
    }

    // Lower wins. Any summary comes before Immediate. Daily comes before Weekly, so an account on
    // the mailbox that asked for a daily summary does not wait a week for the change.
    private static int CadenceRank(string cadence) => cadence switch
    {
        DigestCadence.Daily => 0,
        DigestCadence.Weekly => 1,
        _ => 2
    };
}
