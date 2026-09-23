namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (mirrors SearchIndexViewTests): reads the email template admin
// views from disk and asserts static Razor-source facts, rather than rendering them.
public sealed class EmailTemplateViewSourceTests
{
    private static string ReadView(string fileName)
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "EmailTemplatesAdmin"));
        return File.ReadAllText(Path.Combine(viewsDir, fileName));
    }

    [Fact]
    public void EmailTemplatesIndex_RendersTheNotifyIdentityPartial()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("<partial name=\"_NotifyIdentity\" />", view);
    }

    [Fact]
    public void ThePreviewFrameIsSandboxedWithNoPermissions()
    {
        var view = ReadView("Preview.cshtml");

        Assert.Contains("sandbox=\"\"", view);
        Assert.Contains("srcdoc=", view);
        Assert.DoesNotContain("allow-scripts", view);
    }

    [Fact]
    public void TheEditFormUsesFormactionForPreviewAndPublish()
    {
        var view = ReadView("Edit.cshtml");

        Assert.Contains("formaction=", view);
        Assert.Contains("/save-and-preview", view);
        Assert.Contains("/publish", view);
    }

    [Fact]
    public void ThePublishButtonIsConditionalOnCanPublish()
    {
        var view = ReadView("Edit.cshtml");

        Assert.Contains("@if (Model.CanPublish)", view);
    }

    [Fact]
    public void VersionActionsSitInSeparateCells()
    {
        var view = ReadView("Versions.cshtml");

        // Accessibility precedent (Zoonou issue 8 fix on main): each action link lives in its own
        // <td>, not stacked inside a single actions cell.
        var previewCellIndex = view.IndexOf("Preview</a>", StringComparison.Ordinal);
        var editCellIndex = view.IndexOf("Edit</a>", StringComparison.Ordinal);
        Assert.True(previewCellIndex > 0);
        Assert.True(editCellIndex > 0);

        var betweenLinks = view[previewCellIndex..editCellIndex];
        Assert.Contains("</td>", betweenLinks);
        Assert.Contains("<td", betweenLinks);
    }
}
