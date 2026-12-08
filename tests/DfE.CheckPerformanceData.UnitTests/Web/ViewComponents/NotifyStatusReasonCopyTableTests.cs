using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.ViewComponents;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.ViewComponents;

public sealed class NotifyStatusReasonCopyTableTests
{
    public static TheoryData<NotifyMockReason> AllReasons()
    {
        var data = new TheoryData<NotifyMockReason>();
        foreach (var reason in Enum.GetValues<NotifyMockReason>()) data.Add(reason);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void EveryReason_HasCopyWithAHeadingAndABody(NotifyMockReason reason)
    {
        Assert.True(NotifyStatusReasonCopyTable.Entries.TryGetValue(reason, out var copy));
        Assert.False(string.IsNullOrWhiteSpace(copy.Heading));
        Assert.False(string.IsNullOrWhiteSpace(copy.Body));
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void EveryReasonButNoLinkBase_HasAChangeLinkInTheSettingsArea(NotifyMockReason reason)
    {
        var copy = NotifyStatusReasonCopyTable.Entries[reason];

        if (reason == NotifyMockReason.NoLinkBase)
        {
            Assert.Null(copy.LinkText);
            Assert.Null(copy.LinkHref);
            return;
        }

        Assert.False(string.IsNullOrWhiteSpace(copy.LinkText));
        Assert.NotNull(copy.LinkHref);
        Assert.StartsWith("/admin/notifications/settings", copy.LinkHref, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTable_HasNoEntryForAValueThatIsNotAReason()
    {
        Assert.Equal(Enum.GetValues<NotifyMockReason>().Length, NotifyStatusReasonCopyTable.Entries.Count);
    }
}
