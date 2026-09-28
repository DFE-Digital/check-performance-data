namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests): reads the .cshtml straight off disk
// and asserts static Razor-source facts, with no WebApplicationFactory or RazorProjectEngine
// involved.
public sealed class NotifySettingsViewTests
{
    private static string ReadView(string name)
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "NotifySettings"));
        return File.ReadAllText(Path.Combine(viewsDir, name));
    }

    [Fact]
    public void ApiKeyInput_IsPasswordType_AutocompleteOff_SpellcheckFalse()
    {
        var view = ReadView("ApiKey.cshtml");

        Assert.Contains("type=\"password\"", view);
        Assert.Contains("autocomplete=\"off\"", view);
        Assert.Contains("spellcheck=\"false\"", view);
    }

    [Fact]
    public void ApiKeyInput_HasNoValueAttribute()
    {
        var view = ReadView("ApiKey.cshtml");

        Assert.DoesNotContain("value=\"@Model.ApiKey\"", view);
        Assert.DoesNotContain("value=\"@Model.ApiKeyValue\"", view);
    }
}
