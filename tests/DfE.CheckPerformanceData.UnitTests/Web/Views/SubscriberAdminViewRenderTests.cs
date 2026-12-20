using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see NotificationsAdminLayoutViewTests, AdminLayoutRenderTests):
// _AdminLayout only ever renders a PageBanner section, so a view that never declares one can
// never show a flash message, regardless of what the controller puts in TempData.
public sealed class SubscriberAdminViewRenderTests
{
    private static string ReadView(string name)
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(
            repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "SubscriberAdmin", name));
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;

    [Fact]
    public void Index_DeclaresAPageBanner_ReadingTheSameFlashKeyThePersonPageUses()
    {
        var index = ReadView("Index.cshtml");
        var person = ReadView("Person.cshtml");

        Assert.Contains("@section PageBanner", index);
        Assert.Contains("TempData[\"SubscriberAdminResult\"]", index);

        // Both pages must read the identical TempData key — the erase action redirects to the
        // search page, and other actions (turn off/on) redirect to the person page, so the two
        // views are the only two places that key's value is ever consumed.
        Assert.Contains("TempData[\"SubscriberAdminResult\"]", person);
    }

    [Theory]
    [InlineData("Person.cshtml")]
    [InlineData("TurnOff.cshtml")]
    [InlineData("TurnOn.cshtml")]
    [InlineData("Erase.cshtml")]
    public void PersonRelatedViews_NeverPutTheAddressInTheTitle(string viewName)
    {
        var view = ReadView(viewName);
        var titleLine = view.Split('\n').Single(l => l.Contains("ViewData[\"Title\"] ="));

        // The address goes into browser history and, with analytics consent, a client-side tag's
        // page_title — the H1 further down the page may still show it.
        Assert.DoesNotContain("Model.Email", titleLine);
        Assert.DoesNotContain("Model.Person.Email", titleLine);
    }

    [Fact]
    public void Index_PagesTheResultsWithGovukPagination_AndKeepsTheTableInsideAScrollableRegion()
    {
        var index = ReadView("Index.cshtml");

        Assert.Contains("<govuk-pagination>", index);
        Assert.Contains("<govuk-pagination-next", index);
        Assert.Contains("<govuk-pagination-previous", index);
        Assert.Contains("Model.Total", index);

        // A wide table must scroll inside its own keyboard-reachable region rather than push the
        // whole page sideways on a phone.
        Assert.Contains("app-table-scroll", index);
        Assert.Contains("tabindex=\"0\"", index);
        Assert.Contains("role=\"region\"", index);
    }
}
