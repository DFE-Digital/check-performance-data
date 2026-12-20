namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests): reads
// Views/PageTreeAdmin/PublishAndNotify.cshtml from disk and asserts static Razor-source facts
// about the volume-guard markup, without a rendering host.
public sealed class PublishAndNotifyViewTests
{
    private static string ReadView()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "PageTreeAdmin"));
        return File.ReadAllText(Path.Combine(viewsDir, "PublishAndNotify.cshtml"));
    }

    [Fact]
    public void TheConfirmButton_PreventsADoubleClick()
    {
        var view = ReadView();
        var button = view[view.IndexOf("govuk-button--warning", StringComparison.Ordinal)..];
        button = button[..button.IndexOf('>')];

        Assert.Contains("data-prevent-double-click=\"true\"", button);
    }

    [Fact]
    public void TheView_HasAnOverrideCeilingCheckbox()
    {
        var view = ReadView();

        Assert.Contains("name=\"overrideCeiling\"", view);
        Assert.Contains("type=\"checkbox\"", view);
    }

    [Fact]
    public void TheView_WarnsWhenOverTheCeiling_KeyedOnRecipientCeiling()
    {
        var view = ReadView();

        Assert.Contains("overCeiling", view);
        Assert.Contains("preview.RecipientCeiling", view);
    }

    [Fact]
    public void TheView_LinksTheErrorSummaryToTheCheckbox()
    {
        var view = ReadView();

        Assert.Contains("href=\"#overrideCeiling\"", view);
    }

    [Fact]
    public void TheCheckbox_ComesBeforeAnyHiddenFallbackInput()
    {
        // GDS DOM-order rule: the checkbox input and its label must not have a hidden
        // fallback input placed between them, or the tick mark and focus ring stop
        // rendering. This view has no hidden fallback for overrideCeiling at all (an
        // absent bool binds false), so the guard is simply that none exists.
        var view = ReadView();

        Assert.DoesNotContain("name=\"overrideCeiling\" value=\"false\"", view);
    }

    [Fact]
    public void TheHeldSendingInset_NeverShowsAlongsideTheBlockedError()
    {
        var view = ReadView();

        Assert.Contains("Model.SendingHeld && !blocked", view);
    }

    [Fact]
    public void ThePageEditor_HintsThatAScheduledPublishNeverSendsEmails()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "ContentPage"));
        var edit = File.ReadAllText(Path.Combine(viewsDir, "Edit.cshtml"));

        Assert.Contains("A scheduled publish never sends emails.", edit);
    }
}
