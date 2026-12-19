using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// Two accounts can share a mailbox and choose different cadences. The mailbox gets one email,
/// held for a summary when any account on it chose one, and Daily wins over Weekly. The kept member
/// is the one that chose that cadence, so the held change belongs to a follow with that cadence.
/// </summary>
public sealed class AudienceDedupeCadenceTests
{
    private const string Shared = "shared@school.test";
    private static readonly DateTime Now = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private static AudienceMember Member(string cadence, bool signedIn, int minutes) => new(
        Guid.NewGuid(), Shared, signedIn, Now.AddMinutes(minutes), cadence, Guid.NewGuid());

    [Theory]
    [InlineData(DigestCadence.Immediate, DigestCadence.Daily, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Weekly, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Weekly, DigestCadence.Daily, DigestCadence.Daily)]
    [InlineData(DigestCadence.Daily, DigestCadence.Weekly, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Immediate, DigestCadence.Immediate)]
    public void Dedupe_KeepsTheMemberWhoseCadenceWins(string preferred, string other, string expected)
    {
        // The preferred member is signed in and older, so it wins every other tie-break.
        var first = Member(preferred, signedIn: true, minutes: 0);
        var second = Member(other, signedIn: false, minutes: 5);

        var (keep, duplicates) = AudienceDedupe.Dedupe([first, second]);

        var kept = Assert.Single(keep);
        Assert.Equal(expected, kept.Cadence);
        Assert.Equal(expected != DigestCadence.Immediate, kept.IsHeldForDigest);
        var expectedKept = first.Cadence == expected ? first : second;
        Assert.Equal(expectedKept.SubscriberId, kept.SubscriberId);
        Assert.Equal(expectedKept.PageSubscriptionId, kept.PageSubscriptionId);
        Assert.Single(duplicates);
    }

    [Fact]
    public void Dedupe_AmongMembersWithTheWinningCadence_UsesTheUsualTieBreak()
    {
        var anonymousDaily = Member(DigestCadence.Daily, signedIn: false, minutes: 0);
        var signedInDaily = Member(DigestCadence.Daily, signedIn: true, minutes: 5);
        var signedInImmediate = Member(DigestCadence.Immediate, signedIn: true, minutes: -5);

        var (keep, duplicates) = AudienceDedupe.Dedupe([anonymousDaily, signedInDaily, signedInImmediate]);

        Assert.Equal(signedInDaily.SubscriberId, Assert.Single(keep).SubscriberId);
        Assert.Equal(2, duplicates.Count);
    }
}
