using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.PageTree;

// Razor-source checks that look past "the text is in the file": a guarded element must sit inside
// its guard, and an id that one element names must be the id that another element renders.
public sealed class PageFollowersViewGuardTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string WebFile(params string[] parts) => File.ReadAllText(Path.Combine(
        [Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..", "src", "DfE.CheckPerformanceData.Web", .. parts]));

    // The body of the "@if (guard)" block that comes last before the index: from its "{" to the
    // matching "}". Returns the start and end of the body in the source.
    private static (int Start, int End) GuardedBody(string src, string guard, int before)
    {
        var at = src.LastIndexOf(guard, before, StringComparison.Ordinal);
        Assert.True(at >= 0, $"No {guard} before index {before}");
        var open = src.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return (open, i);
        }

        Assert.Fail($"The block of {guard} is not closed");
        return default;
    }

    private static void AssertInsideGuard(string src, string guard, string element)
    {
        var matches = Regex.Matches(src, Regex.Escape(element));
        Assert.NotEmpty(matches);
        foreach (Match match in matches)
        {
            var (start, end) = GuardedBody(src, guard, match.Index);
            Assert.True(match.Index > start && match.Index < end, $"{element} at {match.Index} is outside {guard}");
        }
    }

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
