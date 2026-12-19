namespace DfE.CheckPerformanceData.Application.UnitTests.ContentPages;

// The notification button markup uses the gem-c-single-page-notification-button classes.
// Without the rules in site.css the button shows as a plain browser button or an underlined link.
public sealed class NotificationButtonStylesheetTests
{
    private static string ReadSiteCss()
    {
        var webDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "DfE.CheckPerformanceData.Web"));
        return File.ReadAllText(Path.Combine(webDir, "wwwroot", "css", "site.css")).Replace("\r\n", "\n");
    }

    [Theory]
    [InlineData(".gem-c-single-page-notification-button__submit {")]
    [InlineData("a.gem-c-single-page-notification-button__submit {")]
    [InlineData(".gem-c-single-page-notification-button__submit:focus {")]
    [InlineData(".gem-c-single-page-notification-button__submit:hover {")]
    [InlineData(".gem-c-single-page-notification-button__icon {")]
    [InlineData(".gem-c-single-page-notification-button {")]
    public void SiteCss_HoldsTheNotificationButtonRule(string selector)
    {
        Assert.Contains(selector, ReadSiteCss());
    }

    [Fact]
    public void SiteCss_GivesTheButtonA1pxBorder_AndTheAnchorNoUnderline()
    {
        var css = ReadSiteCss();
        var start = css.IndexOf("\n.gem-c-single-page-notification-button__submit {", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Contains("border: 1px solid", css[start..Math.Min(start + 400, css.Length)]);

        var anchor = css.IndexOf("\na.gem-c-single-page-notification-button__submit {", StringComparison.Ordinal);
        Assert.True(anchor >= 0);
        Assert.Contains("text-decoration: none", css[anchor..Math.Min(anchor + 200, css.Length)]);
    }
}
