using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class PageChangedEmailValuesTests
{
    [Fact]
    public void BuildsAbsoluteLinksFromTheBase()
    {
        var values = PageChangedEmailValues.For(
            "Key stage 4 results", "guidance/ks4-results", "/notifications/unsubscribe/tok",
            "https://cpd.example.gov.uk/");

        Assert.Equal("Key stage 4 results", values["PageTitle"]);
        Assert.Equal("https://cpd.example.gov.uk/guidance/ks4-results", values["PageUrl"]);
        Assert.Equal("https://cpd.example.gov.uk/notifications", values["ManageUrl"]);
        Assert.Equal("https://cpd.example.gov.uk/notifications/unsubscribe/tok", values["UnsubscribeUrl"]);
    }

    [Fact]
    public void WithNoUnsubscribePath_PointsAtThePreferencesPage()
    {
        var values = PageChangedEmailValues.For(
            "Key stage 4 results", "guidance/ks4-results", null, "https://cpd.example.gov.uk/");

        Assert.Equal("https://cpd.example.gov.uk/notifications", values["UnsubscribeUrl"]);
    }
}
