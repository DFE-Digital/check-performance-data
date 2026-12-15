using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// Helpers for Razor-source tests that must look past "the text is in the file". A guarded element
// must sit inside the block of its "@if (...)", not only somewhere in the same file.
public static class RazorSourceGuards
{
    public static string WebFile(string thisFile, int levelsToRepoRoot, params string[] parts)
    {
        var up = Enumerable.Repeat("..", levelsToRepoRoot);
        return File.ReadAllText(Path.Combine(
            [Path.GetDirectoryName(thisFile)!, .. up, "src", "DfE.CheckPerformanceData.Web", .. parts]));
    }

    // The body of the "@if (guard)" block that comes last before the index, from its "{" to the
    // matching "}".
    private static (int Start, int End) GuardedBody(string src, string guard, int before)
    {
        var at = src.LastIndexOf(guard, before, StringComparison.Ordinal);
        Assert.True(at >= 0, $"No {guard} before index {before}");
        var open = src.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return (open, i);
        }

        Assert.Fail($"The block of {guard} is not closed");
        return default;
    }

    /// <summary>Each occurrence of <paramref name="element"/> is inside the block of <paramref name="guard"/>.</summary>
    public static void AssertInsideGuard(string src, string guard, string element)
    {
        var matches = Regex.Matches(src, Regex.Escape(element));
        Assert.NotEmpty(matches);
        foreach (Match match in matches)
        {
            var (start, end) = GuardedBody(src, guard, match.Index);
            Assert.True(match.Index > start && match.Index < end, $"{element} at {match.Index} is outside {guard}");
        }
    }
}
