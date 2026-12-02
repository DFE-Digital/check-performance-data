namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Analytics;

using DfE.CheckPerformanceData.Web.Analytics;

public sealed class QueryRedactionTests
{
    [Theory]
    [InlineData("includedSearch=John+Smith", "includedSearch=%5Bredacted%5D")]
    [InlineData("nonIncludedSearch=Jane&activeTab=included", "nonIncludedSearch=%5Bredacted%5D&activeTab=included")]
    [InlineData("query=smi", "query=%5Bredacted%5D")]
    [InlineData("INCLUDEDSEARCH=x", "INCLUDEDSEARCH=%5Bredacted%5D")]
    public void Redact_masks_denylisted_param_values(string input, string expected)
        => Assert.Equal(expected, QueryRedaction.Redact(input));

    [Theory]
    [InlineData("q=pupil+premium")]                 // site search term is intentionally kept (R21)
    [InlineData("includedPage=2&activeTab=included")]
    public void Redact_leaves_other_params_untouched(string input)
        => Assert.Equal(input, QueryRedaction.Redact(input));

    [Fact]
    public void Redact_keeps_empty_values_empty()
        => Assert.Equal("includedSearch=&activeTab=included",
            QueryRedaction.Redact("includedSearch=&activeTab=included"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Redact_passes_through_null_and_empty(string? input)
        => Assert.Equal(input, QueryRedaction.Redact(input));

    [Theory]
    [InlineData("/admin/notifications/subscribers", true)]
    [InlineData("/admin/notifications/subscribers/", true)]
    [InlineData("/Admin/Notifications/Subscribers/abc", true)]
    [InlineData("/admin/notifications", false)]
    [InlineData("/admin/pages", false)]
    [InlineData("/search", false)]
    [InlineData(null, false)]
    public void IsFullyRedactedPath_MatchesTheAdminNotificationsPrefixOnly(string? path, bool expected)
        => Assert.Equal(expected, QueryRedaction.IsFullyRedactedPath(path));

    [Theory]
    [InlineData("/admin/notifications/subscribers", true)]
    [InlineData("/notifications/confirm/abc123", true)]
    [InlineData("/Notifications/Confirm/abc123", true)]
    [InlineData("/notifications/confirm/", true)]
    [InlineData("/notifications/preferences/abc123", true)]
    [InlineData("/Notifications/Preferences/abc123", true)]
    [InlineData("/notifications", false)]
    [InlineData("/notifications/unsubscribe/abc123", false)]
    [InlineData("/admin/pages", false)]
    [InlineData(null, false)]
    public void SuppressesThirdPartyAnalytics_CoversAdminNotificationsAndTheConfirmPage(string? path, bool expected)
        => Assert.Equal(expected, QueryRedaction.SuppressesThirdPartyAnalytics(path));

    [Fact]
    public void Redact_MaskAll_MasksEveryQueryValue()
        => Assert.Equal(
            "q=%5Bredacted%5D&page=%5Bredacted%5D",
            QueryRedaction.Redact("q=a@b.test&page=2", maskAll: true));

    [Fact]
    public void Redact_MaskAll_LeavesEmptyValuesEmpty()
        => Assert.Equal(
            "q=&page=%5Bredacted%5D",
            QueryRedaction.Redact("q=&page=2", maskAll: true));
}
