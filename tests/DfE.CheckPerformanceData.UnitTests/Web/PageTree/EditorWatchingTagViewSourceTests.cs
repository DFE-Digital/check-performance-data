namespace DfE.CheckPerformanceData.UnitTests.Web.PageTree;

public sealed class EditorWatchingTagViewSourceTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Fact]
    public void EditorView_RendersTheWatchingTagFromTheFollowerCount_AfterTheStatusTags()
    {
        var edit = File.ReadAllText(Path.Combine(
            Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "ContentPage", "Edit.cshtml"));

        var status = edit.IndexOf("Model.DraftVersionLabel is not null", StringComparison.Ordinal);
        var tag = edit.IndexOf("/Views/ContentPage/_WatchingTag.cshtml", StringComparison.Ordinal);
        Assert.True(status >= 0 && tag > status, "The watching tag partial must follow the status tags.");
        Assert.Contains("Model.FollowerCount", edit);
    }
}
