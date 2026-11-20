using DfE.CheckPerformanceData.Web.Controllers;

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

    private static string WebFile(params string[] parts) => File.ReadAllText(Path.Combine(
        [Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..", "src", "DfE.CheckPerformanceData.Web", .. parts]));

    private static string FollowersPartial() => WebFile("Views", "Shared", "Notifications", "_PageFollowers.cshtml");

    // Each form posts to an action that validates a token, and a literal action gets none for free.
    [Fact]
    public void FollowerList_EveryPostForm_CarriesAnAntiforgeryToken()
    {
        var src = FollowersPartial();
        var forms = System.Text.RegularExpressions.Regex.Matches(src, @"<form method=""post""[\s\S]*?</form>");
        Assert.Equal(2, forms.Count);
        Assert.All(forms, f => Assert.Contains("@Html.AntiForgeryToken()", f.Value));
    }

    [Fact]
    public void FollowerList_ShowsTheListName_AndAFormToChangeIt_OutsideTheNoFollowersBranch()
    {
        var src = FollowersPartial();
        Assert.Contains("List name:", src);
        Assert.Contains("/list-name\"", src);
        Assert.Contains("<label class=\"govuk-label\" for=\"@PageFollowerAdminController.ListNameFieldId\">Change list name</label>", src);
        Assert.Contains("Model.CanRenameList", src);

        // A page that nobody follows yet can still be named.
        Assert.True(src.IndexOf("/list-name", StringComparison.Ordinal) < src.IndexOf("Model.Total == 0", StringComparison.Ordinal));
    }

    [Fact]
    public void FollowerList_ErrorSummary_LinksToTheFieldTheErrorIsAbout()
    {
        Assert.Contains("PageFollowerAdminController.ErrorFieldKey", FollowersPartial());
    }

    [Fact]
    public void SubscribersTab_ShowsTheListName_ToAnEditorWhoCannotChangeIt()
    {
        var src = WebFile("Views", "ContentPage", "_SubscribersTab.cshtml");
        var readOnly = src[src.IndexOf("else", StringComparison.Ordinal)..];
        Assert.Contains("List name:", readOnly);
        Assert.Contains("Model.ListName", readOnly);
    }

    [Fact]
    public void PageFollowersDetail_RendersTheSharedPartial_ByItsFullPath()
    {
        Assert.Contains("\"~/Views/Shared/Notifications/_PageFollowers.cshtml\"",
            WebFile("Views", "PageFollowerAdmin", "Detail.cshtml"));
    }

    [Fact]
    public void SubscribeWidgetEditor_ShowsTheListName_ForBothModes()
    {
        var src = WebFile("Views", "Shared", "ContentPages", "_EditWidget.cshtml");
        var start = src.IndexOf("case \"subscribe\":", StringComparison.Ordinal);
        var block = src[start..src.IndexOf("break;", start, StringComparison.Ordinal)];

        Assert.Contains("List name:", block);
        Assert.Contains("PageFollowersTabModel.ListNameViewDataKey", block);
        Assert.Contains("data-cpb-subscribe-listname", block);
        Assert.Contains("data-list-name=\"@list.Name\"", block);
        Assert.Contains("href=\"#subscribers\"", block);
    }

    // The CSP allows no inline handlers, so the editor script lives in a file.
    [Fact]
    public void SubscribeWidgetEditor_Script_UpdatesTheShownListName_FromAFile()
    {
        var edit = EditView();
        Assert.Contains("~/js/cms-subscribe-widget-editor.js", edit);
        Assert.DoesNotContain("data-cpb-subscribe-mode]').forEach", edit);

        var js = WebFile("wwwroot", "js", "cms-subscribe-widget-editor.js");
        Assert.Contains("data-cpb-subscribe-listname", js);
        Assert.Contains("textContent", js);
        Assert.DoesNotContain("innerHTML", js);
    }
}
