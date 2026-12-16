namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Analytics;

using DfE.CheckPerformanceData.Web.Analytics;

public sealed class QueryRedactionTests
{
    [Theory]
    [InlineData("includedSearch=John+Smith", "includedSearch=%5Bredacted%5D")]
    [InlineData("page=abc&intent=0A1B2C", "page=abc&intent=%5Bredacted%5D")]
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
    [InlineData("/notifications", true)]
    [InlineData("/notifications/unsubscribe/abc123", true)]
    [InlineData("/Notifications/Unsubscribe/abc123", true)]
    [InlineData("/notifications/confirmed", true)]
    [InlineData("/Notifications/Confirmed", true)]
    [InlineData("/notifications/confirmed/", true)]
    [InlineData("/notifications/confirmedx", true)]
    [InlineData("/admin/pages/3f2b8c1e-5a4d-4e7b-9c10-2d6e8f0a1b3c/edit", true)]
    [InlineData("/Admin/Pages/3F2B8C1E-5A4D-4E7B-9C10-2D6E8F0A1B3C/Edit", true)]
    [InlineData("/admin/pages/3f2b8c1e-5a4d-4e7b-9c10-2d6e8f0a1b3c/edit/", true)]
    [InlineData("/notifications/lists/staff-news/join", true)]
    [InlineData("/Notifications/Lists/staff-news/Join/", true)]
    [InlineData("/notifications/pages/3f2b8c1e-5a4d-4e7b-9c10-2d6e8f0a1b3c/follow", true)]
    [InlineData("/notifications/", true)]
    [InlineData("/notifications/anything/below", true)]
    [InlineData("/notificationsfoo", false)]
    [InlineData("/admin/pages/not-a-guid/edit", false)]
    [InlineData("/admin/pages/3f2b8c1e-5a4d-4e7b-9c10-2d6e8f0a1b3c/history", false)]
    [InlineData("/admin/pages", false)]
    [InlineData("/admin/pages/edit", false)]
    [InlineData("/admin/pages/edit/", false)]
    [InlineData("/admin/pages//edit", false)]
    [InlineData(null, false)]
    public void SuppressesThirdPartyAnalytics_CoversAdminNotificationsAndTheConfirmPage(string? path, bool expected)
        => Assert.Equal(expected, QueryRedaction.SuppressesThirdPartyAnalytics(path));

    [Theory]
    [InlineData("fq=a%40b.test", "fq=%5Bredacted%5D")]
    [InlineData("FQ=a@b.test&tab=x", "FQ=%5Bredacted%5D&tab=x")]
    public void Redact_masks_the_subscriber_filter_param(string input, string expected)
        => Assert.Equal(expected, QueryRedaction.Redact(input));

    [Theory]
    [InlineData("/notifications/confirm/abc123", "/notifications/confirm/[redacted]")]
    [InlineData("/Notifications/Preferences/abc123", "/Notifications/Preferences/[redacted]")]
    [InlineData("/notifications/unsubscribe/abc123", "/notifications/unsubscribe/[redacted]")]
    [InlineData("/notifications/unsubscribe/abc123/", "/notifications/unsubscribe/[redacted]/")]
    [InlineData("/notifications/confirm/", "/notifications/confirm/")]
    [InlineData("/notifications/confirmed", "/notifications/confirmed")]
    [InlineData("/search", "/search")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void RedactPath_masks_the_token_segment(string? input, string? expected)
        => Assert.Equal(expected, QueryRedaction.RedactPath(input));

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

    [Theory]
    [InlineData("//notifications/preferences/TOK", "/notifications/preferences/[redacted]")]
    [InlineData("/notifications//unsubscribe//TOK/extra", "/notifications/unsubscribe/[redacted]/extra")]
    [InlineData("///Notifications///Confirm///TOK", "/Notifications/Confirm/[redacted]")]
    public void RedactPath_MasksTheTokenWhenThePathHasRepeatedSlashes(string path, string expected) =>
        Assert.Equal(expected, QueryRedaction.RedactPath(path));

    [Theory]
    [InlineData("//notifications/preferences/TOK")]
    [InlineData("/notifications//confirm/TOK")]
    [InlineData("//admin//notifications/lists")]
    [InlineData("//notifications//confirmed")]
    public void SuppressesThirdPartyAnalytics_IgnoresRepeatedSlashes(string path) =>
        Assert.True(QueryRedaction.SuppressesThirdPartyAnalytics(path));
}
