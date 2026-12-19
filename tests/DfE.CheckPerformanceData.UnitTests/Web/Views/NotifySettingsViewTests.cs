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

    [Fact]
    public void Index_HasACheckTheApiKeyWorksButton_PostingToVerify()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("action=\"/admin/notifications/settings/verify\"", view);
        Assert.Contains("Check the API key works", view);
    }

    [Fact]
    public void Index_NotesThatReplyToIdsCannotBeCheckedThisWay()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("Reply-to email IDs cannot be checked this way.", view);
    }

    [Fact]
    public void Index_PageBanner_RendersForBothSuccessAndImportant()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("Model.BannerIsSuccess ? \"govuk-notification-banner--success\" : \"\"", view);
        Assert.Contains("Model.BannerIsSuccess ? \"Success\" : \"Important\"", view);
    }

    [Fact]
    public void ApiKeyPage_SaysWhenTheConfiguredKeyIsInUse_AndThatASavedKeyOverridesIt()
    {
        var view = ReadView("ApiKey.cshtml");

        Assert.Contains("Model.ConfiguredKeyLast4", view);
        Assert.Contains("environment's configuration", view);
        Assert.Contains("govuk-inset-text", view);
    }

    [Fact]
    public void ApiKeyPage_LinksToRemoveTheSavedKey_OnlyWhenOneIsSaved()
    {
        var view = ReadView("ApiKey.cshtml");

        Assert.Contains("Model.StoredKeyLast4", view);
        Assert.Contains("href=\"/admin/notifications/settings/api-key/remove\"", view);
    }

    [Fact]
    public void Index_OffersRemove_WhenAKeyIsSavedHere_NotOnlyWhenItIsInUse()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("@if (Model.HasStoredApiKey)", view);
        Assert.DoesNotContain("@if (Model.ApiKeySource == ValueSource.Admin)", view);
    }

    // "ending beef" reads as a sentence when the last 4 characters happen to make a word, so the
    // characters always go in quotes after "ending in".
    [Theory]
    [InlineData("ApiKey.cshtml")]
    [InlineData("Index.cshtml")]
    [InlineData("RemoveApiKey.cshtml")]
    public void KeyLast4_IsQuotedAfterEndingIn(string viewName)
    {
        var view = ReadView(viewName);

        Assert.Contains("ending in '@Model.", view);
        Assert.DoesNotMatch(@"ending @Model\.", view);
    }
}
