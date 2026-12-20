using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class AudienceDedupeTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    private static AudienceMember Member(
        string email, bool signedIn, DateTime createdAtUtc, Guid? id = null) => new(
        id ?? Guid.NewGuid(), email, signedIn, createdAtUtc);

    [Fact]
    public void Dedupe_OneMemberPerAddress_SignedInPreferred()
    {
        var anonymous = Member("shared@school.test", signedIn: false, Now);
        var signedIn = Member("shared@school.test", signedIn: true, Now.AddMinutes(5));

        var (keep, duplicates) = AudienceDedupe.Dedupe([anonymous, signedIn]);

        var kept = Assert.Single(keep);
        Assert.Equal(signedIn.SubscriberId, kept.SubscriberId);
        var duplicate = Assert.Single(duplicates);
        Assert.Equal(anonymous.SubscriberId, duplicate.SubscriberId);
    }

    [Fact]
    public void Dedupe_TieBreaksOnEarliestThenId()
    {
        var earlierId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var laterId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var earlier = Member("shared@school.test", signedIn: true, Now, earlierId);
        var later = Member("shared@school.test", signedIn: true, Now, laterId);

        var (keep, _) = AudienceDedupe.Dedupe([later, earlier]);

        Assert.Equal(earlierId, Assert.Single(keep).SubscriberId);
    }

    [Fact]
    public void Dedupe_DistinctAddressesAreAllKept()
    {
        var a = Member("a@school.test", true, Now);
        var b = Member("b@school.test", true, Now);

        var (keep, duplicates) = AudienceDedupe.Dedupe([a, b]);

        Assert.Equal(2, keep.Count);
        Assert.Empty(duplicates);
    }

    [Fact]
    public void Dedupe_EmptyInputGivesEmptyOutput()
    {
        var (keep, duplicates) = AudienceDedupe.Dedupe([]);

        Assert.Empty(keep);
        Assert.Empty(duplicates);
    }
}
