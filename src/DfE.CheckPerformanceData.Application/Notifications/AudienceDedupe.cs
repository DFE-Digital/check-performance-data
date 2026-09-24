namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// One follower of a page, as far as a send needs to know: which address it is, whether it is a
/// signed-in account, and when the follow was created (the tie-break for which of two rows on one
/// address keeps the email).
/// </summary>
public sealed record AudienceMember(Guid SubscriberId, string Email, bool SignedIn, DateTime CreatedAtUtc);

/// <summary>
/// Collapses an audience to one row per address. Two DfE Sign-in accounts, or a signed-in account
/// and an unmerged anonymous sign-up, can share a mailbox — the partial unique indexes on
/// <c>subscribers</c> allow it deliberately — and a send must put one email in that mailbox, not one
/// per row that happens to point at it.
/// </summary>
public static class AudienceDedupe
{
    /// <summary>
    /// Picks one member per address: the signed-in row when there is a choice, then the earliest
    /// created, then the lowest id, so the result is deterministic when both were created together.
    /// Everything else on that address comes back as a duplicate, so the caller can record it.
    /// </summary>
    public static (IReadOnlyList<AudienceMember> Keep, IReadOnlyList<AudienceMember> Duplicates) Dedupe(
        IEnumerable<AudienceMember> members)
    {
        var keep = new List<AudienceMember>();
        var duplicates = new List<AudienceMember>();

        foreach (var group in members.GroupBy(m => m.Email, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(m => m.SignedIn)
                .ThenBy(m => m.CreatedAtUtc)
                .ThenBy(m => m.SubscriberId)
                .ToList();

            keep.Add(ordered[0]);
            duplicates.AddRange(ordered.Skip(1));
        }

        return (keep, duplicates);
    }
}
