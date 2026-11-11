using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The mailing lists the Email sign-up test page joins. They are data, so these tests pin what the
// test page and the people using it rely on: one of each kind of list, under keys the admin pages
// would accept.
public class DevelopmentTestingMailingListsTests
{
    [Fact]
    public void EveryKey_IsAlreadyNormalised_AndNotReserved()
    {
        Assert.All(DevelopmentTestingMailingLists.All, l =>
        {
            Assert.Equal(MailingListKey.Normalise(l.Key), l.Key);
            Assert.False(MailingListKey.IsReserved(l.Key), l.Key);
        });
    }

    [Fact]
    public void Keys_AreUnique()
    {
        Assert.Equal(
            DevelopmentTestingMailingLists.All.Count,
            DevelopmentTestingMailingLists.All.Select(l => l.Key).Distinct().Count());
    }

    [Fact]
    public void EveryList_HasANameAndADescription()
    {
        Assert.All(DevelopmentTestingMailingLists.All, l =>
        {
            Assert.False(string.IsNullOrWhiteSpace(l.Name), l.Key);
            Assert.False(string.IsNullOrWhiteSpace(l.Description), l.Key);
        });
    }

    // An open list, an open list that asks for a name, and a closed list, whose sign-up button
    // renders nothing.
    [Fact]
    public void TheLists_CoverOpen_AskingForAName_AndClosed()
    {
        var all = DevelopmentTestingMailingLists.All;

        Assert.Contains(all, l => l.IsActive && l.NameCollection == NameCollection.None);
        Assert.Contains(all, l => l.IsActive && l.NameCollection == NameCollection.Required);
        Assert.Contains(all, l => !l.IsActive);
    }
}
