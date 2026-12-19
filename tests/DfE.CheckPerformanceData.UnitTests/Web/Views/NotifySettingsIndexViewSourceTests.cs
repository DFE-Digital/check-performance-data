namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (see SearchIndexViewTests): reads the .cshtml straight off disk
// and asserts static Razor-source facts, with no WebApplicationFactory or RazorProjectEngine
// involved.
public sealed class NotifySettingsIndexViewSourceTests
{
    private static string ReadView()
    {
        var viewPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "NotifySettings", "Index.cshtml"));
        return File.ReadAllText(viewPath);
    }

    [Fact]
    public void AnUnreadableAdminKey_GetsItsOwnMessage_SeparateFromConfigurationWarnings()
    {
        var view = ReadView();

        Assert.Contains("Model.AdminKeyUnreadable", view);
        Assert.Contains("can no longer be read", view);
    }

    [Fact]
    public void ConfiguredValueWarnings_NameTheRealNotifyConfigKey_NotTheInternalPropertyName()
    {
        var view = ReadView();

        Assert.Contains("ConfigKeyName(warning)", view);
        Assert.Contains("Notify:ApiKey", view);
        Assert.Contains("Notify:GenericEmailTemplateId", view);
        Assert.Contains("Notify:ReplyToId", view);
    }
}
