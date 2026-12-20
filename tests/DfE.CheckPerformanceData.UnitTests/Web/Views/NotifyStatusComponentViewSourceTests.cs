namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests): reads the .cshtml straight off disk
// and asserts static Razor-source facts, with no WebApplicationFactory or RazorProjectEngine
// involved.
public sealed class NotifyStatusComponentViewSourceTests
{
    private static string ReadComponentView(string name)
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "Components", "NotifyStatus"));
        return File.ReadAllText(Path.Combine(viewsDir, name));
    }

    [Fact]
    public void ServiceLine_RendersTheServiceLabel()
    {
        var view = ReadComponentView("ServiceLine.cshtml");

        Assert.Contains("Model.ServiceLabel", view);
    }

    [Fact]
    public void ServiceLine_ShowsTheNotSendingTag_UnlessLive()
    {
        var view = ReadComponentView("ServiceLine.cshtml");

        Assert.Contains("@if (!Model.IsLive)", view);
        Assert.Contains("govuk-tag--yellow", view);
        Assert.Contains("Not sending", view);
    }

    [Fact]
    public void ServiceLine_CarriesTheDataAttributeStylingHooksOnto()
    {
        var view = ReadComponentView("ServiceLine.cshtml");

        Assert.Contains("data-notify-identity", view);
    }

    [Fact]
    public void Banner_RendersNothingWhenLive()
    {
        var view = ReadComponentView("Banner.cshtml");

        Assert.Contains("!Model.IsLive && Model.Reasons.Count > 0", view);
    }

    [Fact]
    public void Banner_UsesTheImportantTitleAndRegionRole()
    {
        var view = ReadComponentView("Banner.cshtml");

        Assert.Contains("role=\"region\"", view);
        Assert.Contains("aria-labelledby=\"notify-status-banner-title\"", view);
        Assert.Contains(">Important<", view);
    }

    [Fact]
    public void Banner_MultipleReasons_UsesTheFixedHeadingAndABulletList()
    {
        var view = ReadComponentView("Banner.cshtml");

        Assert.Contains("Emails are not being sent", view);
        Assert.Contains("govuk-list govuk-list--bullet", view);
    }

    [Fact]
    public void Banner_GatesTheChangeLinkOnCanManageSettings()
    {
        var view = ReadComponentView("Banner.cshtml");

        Assert.Contains("Model.CanManageSettings", view);
        Assert.Contains("govuk-notification-banner__link", view);
    }

    [Fact]
    public void ServiceLine_ShowsTheConsoleFakeTagFromTheSharedPartial_UnlessLive()
    {
        var view = ReadComponentView("ServiceLine.cshtml");

        Assert.Contains("_NotifyFakeTag", view);
    }

    [Fact]
    public void FakeTagPartial_IsAGovUkTag_ThatSaysTheFakeWordingInText()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "_NotifyFakeTag.cshtml"));
        var view = File.ReadAllText(viewsDir);

        Assert.Contains("<strong class=\"govuk-tag", view);
        Assert.Contains("NotifyFakeLabel.Text", view);
    }
}
