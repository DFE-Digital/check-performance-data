namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (mirrors EmailTemplateViewSourceTests): reads the mailing-list
// admin views from disk and asserts static Razor-source facts that the render-test harness cannot
// see, because rendering a view in isolation never applies the shared layout that turns
// ViewData["HasError"] into the "Error: " title prefix.
public sealed class MailingListAdminViewSourceTests
{
    private static string ReadView(string fileName)
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "MailingListAdmin"));
        return File.ReadAllText(Path.Combine(viewsDir, fileName));
    }

    [Fact]
    public void TheDetailScreenFlagsHasErrorForTheSharedLayoutsTitlePrefix()
    {
        var view = ReadView("Detail.cshtml");

        // The filter errors live on the view model rather than ModelState, so the shared layout's
        // automatic "Error: " title prefix needs telling explicitly — the same convention as the
        // email template admin views.
        Assert.Contains("ViewData[\"HasError\"] = Model.Errors.Count > 0;", view);
    }

    [Fact]
    public void TheDetailScreenLinksEachMemberAddressToTheirSubscriberPage()
    {
        var view = ReadView("Detail.cshtml");

        Assert.Contains("/admin/notifications/subscribers/@member.SubscriberId", view);
    }
}
