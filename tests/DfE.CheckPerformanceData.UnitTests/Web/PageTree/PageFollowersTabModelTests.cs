using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.PageTree;

// The page editor's Subscribers tab: how many followers it announces in its label.
public sealed class PageFollowersTabModelTests
{
    [Theory]
    [InlineData(0, "Subscribers")]
    [InlineData(1, "Subscribers (1)")]
    [InlineData(3, "Subscribers (3)")]
    [InlineData(1200, "Subscribers (1200)")]
    public void Label_ShowsTheCountInBrackets_OnlyWhenThereIsAFollower(int count, string expected)
    {
        var tab = new PageFollowersTabModel { PageId = Guid.NewGuid(), Count = count };

        Assert.Equal(expected, tab.Label);
    }
}
