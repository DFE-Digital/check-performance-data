namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (mirrors EmailTemplateViewSourceTests): reads the shared recent-
// sends partial from disk and asserts static Razor-source facts, rather than rendering it.
public sealed class RecentTemplateTestSendsViewSourceTests
{
    private static string ReadView()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared"));
        return File.ReadAllText(Path.Combine(viewsDir, "_RecentTemplateTestSends.cshtml"));
    }

    [Fact]
    public void ARowForASendToTheOwnAccountSaysSo()
    {
        var view = ReadView();

        Assert.Contains("send.RecipientKind == \"Own address\"", view);
        Assert.Contains("Own address", view);
    }
}
