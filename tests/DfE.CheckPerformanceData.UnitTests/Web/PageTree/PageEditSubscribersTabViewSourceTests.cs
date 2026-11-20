namespace DfE.CheckPerformanceData.Application.UnitTests.Web.PageTree;

// Static Razor-source assertions for the Subscribers tab in Views/ContentPage/Edit.cshtml.
public sealed class PageEditSubscribersTabViewSourceTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string EditView() => File.ReadAllText(Path.Combine(
        Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..",
        "src", "DfE.CheckPerformanceData.Web", "Views", "ContentPage", "Edit.cshtml"));

    [Fact]
    public void Edit_HasASubscribersTab_LabelledFromTheModel_ForAnExistingPageOnly()
    {
        var src = EditView();

        Assert.Contains("href=\"#subscribers\"", src);
        Assert.Contains("Model.Subscribers.Label", src);
        Assert.Contains("Model.Subscribers is not null", src);
    }

    [Fact]
    public void Edit_SubscribersPanel_SitsAfterTheVersionsPanel_AndOutsideAnyForm()
    {
        var src = EditView();
        var panel = src.IndexOf("_SubscribersTab", StringComparison.Ordinal);
        Assert.True(panel > src.IndexOf("id=\"versions\"", StringComparison.Ordinal));

        // Every <form> opened before the panel has been closed again.
        var before = src[..panel];
        var opened = System.Text.RegularExpressions.Regex.Matches(before, @"<form\b").Count;
        var closed = System.Text.RegularExpressions.Regex.Matches(before, "</form>").Count;
        Assert.Equal(opened, closed);
    }
    // PageTreeAdminController renders this view, so a bare partial name is looked up under
    // Views/PageTreeAdmin and Views/Shared, and the page fails. The partial needs its full path.
    [Fact]
    public void Edit_RefersToTheSubscribersPanel_ByItsFullPath()
    {
        Assert.Contains("\"~/Views/ContentPage/_SubscribersTab.cshtml\"", EditView());
    }

    // A form with a literal action gets no antiforgery token from the form tag helper, and the
    // unsubscribe action validates one.
    [Fact]
    public void FollowerList_UnsubscribeForm_CarriesAnAntiforgeryToken()
    {
        var src = File.ReadAllText(Path.Combine(
            Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "Notifications", "_PageFollowers.cshtml"));
        var start = src.IndexOf("<form method=\"post\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var form = src[start..src.IndexOf("</form>", start, StringComparison.Ordinal)];
        Assert.Contains("@Html.AntiForgeryToken()", form);
    }
}
