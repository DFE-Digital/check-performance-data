using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin.WindowAdmin;

// The result page is drawn twice: by Validate.cshtml after a plain POST, and by validate-progress.js
// from the stream. The two must say the same thing.
public sealed class ValidateViewSourceTests
{
    private const string DetailHook = "data-validate-detail";

    private static readonly string[] SharedText =
    [
        "Validation errors",
        "LAESTAB",
        "Data file",
        "Row",
        "Field",
        "Problem",
        "Sample data",
        "Row 1 is the header row of the CSV file.",
        "moj-scrollable-pane"
    ];

    [Theory]
    [MemberData(nameof(SharedTextCases))]
    public void The_view_and_the_script_both_contain(string text)
    {
        Assert.Contains(text, ReadWebFile("Views", "WindowAdmin", "Validate.cshtml"));
        Assert.Contains(text, ReadWebFile("wwwroot", "js", "validate-progress.js"));
    }

    public static TheoryData<string> SharedTextCases() => [.. SharedText];

    [Fact]
    public void The_detail_container_is_in_both_and_is_not_a_live_region()
    {
        var view = ReadWebFile("Views", "WindowAdmin", "Validate.cshtml");
        var script = ReadWebFile("wwwroot", "js", "validate-progress.js");

        Assert.Contains(DetailHook, script);
        var element = Assert.Single(view.Split('\n'), line => line.Contains(DetailHook));
        Assert.DoesNotContain("aria-live", element);
    }

    private static string ReadWebFile(params string[] relativeSegments) =>
        File.ReadAllText(Path.Combine([WebRoot(), .. relativeSegments]));

    private static string WebRoot()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", ".."));
        return Path.Combine(repoRoot, "src", "DfE.CheckPerformanceData.Web");
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
