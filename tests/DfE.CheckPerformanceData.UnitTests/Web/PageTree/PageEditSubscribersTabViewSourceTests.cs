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
}
