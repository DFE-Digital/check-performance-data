using System.Runtime.CompilerServices;
using System.Text.Json;
using DfE.CheckPerformanceData.Infrastructure.Ingress;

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
        "Showing the first",
        "then validate again to see the rest.",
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

    [Fact]
    public void The_script_reads_each_member_that_the_stream_sends()
    {
        var script = ReadWebFile("wwwroot", "js", "validate-progress.js");
        var progress = StreamedProgress();

        var rowErrorsMember = Assert.Single(progress.EnumerateObject(), m => m.Value.ValueKind == JsonValueKind.Array);
        Assert.Contains($"data.{rowErrorsMember.Name}", script);

        var members = rowErrorsMember.Value[0].EnumerateObject().Select(m => m.Name).ToList();
        Assert.Equal(5, members.Count);
        Assert.All(members, member => Assert.Contains($"error.{member}", script));
    }

    [Fact]
    public void The_script_puts_the_sample_data_note_in_the_detail_and_not_in_the_live_region()
    {
        var script = ReadWebFile("wwwroot", "js", "validate-progress.js");

        Assert.DoesNotContain("buildSampleNote", FunctionBody(script, "showSummary"));
        Assert.Contains("buildSampleNote", FunctionBody(script, "showDetail"));
    }

    private static JsonElement StreamedProgress()
    {
        var progress = new ValidationProgress("Failed", "failed", 1, 1, 0, 1, true, true, null,
            [new IngressRowError("8604071", "pupils", 4, "URN", "The cell is empty.")]);
        var json = JsonSerializer.Serialize(progress, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonDocument.Parse(json).RootElement;
    }

    private static string FunctionBody(string script, string name)
    {
        var start = script.IndexOf($"function {name}(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"function {name} not found");
        var next = script.IndexOf("\n        function ", start + 1, StringComparison.Ordinal);
        return script[start..(next < 0 ? script.Length : next)];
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
