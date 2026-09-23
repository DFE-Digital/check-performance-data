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
    public void Partial_InjectsTheNotifyIdentity()
    {
        var view = ReadPartial();

        Assert.Contains(
            "@inject DfE.CheckPerformanceData.Application.Notify.INotifyIdentity NotifyIdentity",
            view);
    }

    [Fact]
    public void Partial_RendersTheServiceLabel()
    {
        var view = ReadPartial();

        Assert.Contains("NotifyIdentity.ServiceLabel", view);
    }

    [Fact]
    public void Partial_ShowsTheFakeTag_OnlyWhenFake()
    {
        var view = ReadPartial();

        Assert.Contains("@if (", view);
        Assert.Contains("NotifyIdentity.IsFake)", view);
        Assert.Contains("govuk-tag--yellow", view);
        Assert.Contains("emails are logged, not sent", view);
    }

    [Fact]
    public void Partial_CarriesATestHook()
    {
        var view = ReadPartial();

        Assert.Contains("data-notify-identity", view);
    }
}
