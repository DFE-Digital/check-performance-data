using DfE.CheckPerformanceData.Application.UnitTests.Web;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.PageTree;

// Razor-source checks that look past "the text is in the file": a guarded element must sit inside
// its guard, and an id that one element names must be the id that another element renders.
public sealed class PageFollowersViewGuardTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string WebFile(params string[] parts) => RazorSourceGuards.WebFile(ThisFilePath(), 4, parts);

    private static void AssertInsideGuard(string src, string guard, string element) =>
        RazorSourceGuards.AssertInsideGuard(src, guard, element);

    [Fact]
    public void Edit_TheSubscribersTabAndItsPanel_AreEachInsideTheGuardForAnExistingPage()
    {
        var src = WebFile("Views", "ContentPage", "Edit.cshtml");

        AssertInsideGuard(src, "@if (Model.Subscribers is not null)", "href=\"#subscribers\"");
        AssertInsideGuard(src, "@if (Model.Subscribers is not null)", "~/Views/ContentPage/_SubscribersTab.cshtml");
    }

    [Fact]
    public void PageFollowers_TheListNameErrorMessage_IsInsideItsGuard_AndItsIdIsTheOneTheInputNames()
    {
        var src = WebFile("Views", "Shared", "Notifications", "_PageFollowers.cshtml");

        AssertInsideGuard(src, "@if (nameProblem is not null)", "id=\"page-list-name-error\"");
        Assert.Contains("aria-describedby=\"page-list-name-hint@(nameProblem is null ? \"\" : \" page-list-name-error\")\"", src);
        Assert.Contains("id=\"page-list-name-hint\"", src);
    }

    // The controller puts ListNameFieldId in TempData under ErrorFieldKey. The error summary links
    // to that id, so the input must render the same id, and the label must name it too.
    [Fact]
    public void PageFollowers_TheErrorSummaryLink_TheLabel_AndTheInput_UseOneId()
    {
        var src = WebFile("Views", "Shared", "Notifications", "_PageFollowers.cshtml");

        Assert.Contains("var problemField = TempData[PageFollowerAdminController.ErrorFieldKey] as string;", src);
        Assert.Contains("<a href=\"#@(problemField ??", src);
        Assert.Contains("var nameField = PageFollowerAdminController.ListNameFieldId;", src);
        Assert.Contains("id=\"@nameField\"", src);
        Assert.Contains("for=\"@PageFollowerAdminController.ListNameFieldId\"", src);
        AssertInsideGuard(src, "@if (Model.CanRenameList)", "id=\"@nameField\"");
    }
}
