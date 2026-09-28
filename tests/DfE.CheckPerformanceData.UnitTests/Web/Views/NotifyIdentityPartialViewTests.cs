namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests): reads the .cshtml straight off disk and
// asserts static Razor-source facts, with no WebApplicationFactory or RazorProjectEngine involved.
public sealed class NotifyIdentityPartialViewTests
{
    private static string ReadPartial()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared"));
        return File.ReadAllText(Path.Combine(viewsDir, "_NotifyIdentity.cshtml"));
    }

    [Fact]
    public void Partial_InjectsTheNotifyRuntime()
    {
        var view = ReadPartial();

        Assert.Contains(
            "@inject DfE.CheckPerformanceData.Application.Notify.INotifyRuntime NotifyRuntime",
            view);
    }

    [Fact]
    public void Partial_RendersTheServiceLabel()
    {
        var view = ReadPartial();

        Assert.Contains("notifyState.ServiceLabel", view);
    }

    [Fact]
    public void Partial_ShowsTheNotSendingTag_UnlessLive()
    {
        var view = ReadPartial();

        Assert.Contains("@if (!notifyState.IsLive)", view);
        Assert.Contains("govuk-tag--yellow", view);
        Assert.Contains("Not sending", view);
    }

    [Fact]
    public void Partial_CarriesATestHook()
    {
        var view = ReadPartial();

        Assert.Contains("data-notify-identity", view);
    }
}
