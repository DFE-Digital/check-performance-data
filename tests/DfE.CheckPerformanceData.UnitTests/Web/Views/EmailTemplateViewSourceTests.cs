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
    public void ThePreviewViewDistinguishesNotifyRespondingWithNoHtmlFromNotifyBeingUnavailable()
    {
        var view = ReadView("Preview.cshtml");

        // Three distinct states: rendered HTML, a live answer with no HTML, and no live answer at
        // all. Only the third may say the preview is unavailable — Notify answering with no HTML
        // is a different, honest message.
        Assert.Contains("else if (Model.Preview.LiveAvailable)", view);
        Assert.Contains("GOV.UK Notify did not return a formatted version", view);
        Assert.Contains("is not available right now", view);
    }

    [Fact]
    public void TheCreateFormLinksErrorsToTheirFieldsWithInlineMessages()
    {
        var view = ReadView("New.cshtml");

        Assert.Contains("<a href=\"#@(error.Field", view);
        Assert.Contains("govuk-form-group--error", view);
        Assert.Contains("id=\"Name-error\"", view);
        Assert.Contains("id=\"Trigger-error\"", view);
        // Without these two, a screen-reader user who follows the summary link to the trigger
        // fieldset hears the radio's label but never the error: no red form-group bar and no
        // aria-describedby announcing it when the group receives focus.
        Assert.Contains("aria-describedby=\"@(triggerError", view);
        Assert.Contains(
            "<div class=\"govuk-form-group @(triggerError is not null ? \"govuk-form-group--error\" : \"\")\">",
            view);
    }

    [Fact]
    public void TheDetailsFormLinksErrorsToTheirFieldsWithInlineMessages()
    {
        var view = ReadView("Details.cshtml");

        Assert.Contains("<a href=\"#@error.Field\">", view);
        Assert.Contains("govuk-form-group--error", view);
        Assert.Contains("id=\"Name-error\"", view);
    }

    [Fact]
    public void TheEditFormsCharacterCountHasAMessageElementGovukFrontendCanInitialise()
    {
        var view = ReadView("Edit.cshtml");

        // Without this element, govuk-frontend's character-count script never initialises — the
        // count and status text it would otherwise write into the page simply never appear.
        Assert.Contains("id=\"Subject-info\" class=\"govuk-hint govuk-character-count__message\"", view);
        Assert.Contains("Subject-hint Subject-info", view);
    }

    [Fact]
    public void TheEditFormsFieldsIncludeTheirErrorIdInAriaDescribedbyWhenInError()
    {
        var view = ReadView("Edit.cshtml");

        Assert.Contains("Subject-hint Subject-info@(subjectError is not null ? \" Subject-error\" : \"\")", view);
        Assert.Contains("Body-hint@(bodyError is not null ? \" Body-error\" : \"\")", view);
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

        // Each action link lives in its own <td>, not stacked inside a single actions cell — a
        // screen reader announces each link's cell separately instead of running them together.
        var previewCellIndex = view.IndexOf("Preview</a>", StringComparison.Ordinal);
        var editCellIndex = view.IndexOf("Edit</a>", StringComparison.Ordinal);
        Assert.True(previewCellIndex > 0);
        Assert.True(editCellIndex > 0);

        var betweenLinks = view[previewCellIndex..editCellIndex];
        Assert.Contains("</td>", betweenLinks);
        Assert.Contains("<td", betweenLinks);
    }
}
