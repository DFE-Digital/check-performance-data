using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// A GOV.UK Notify template id or reply-to id is an identifier of one Notify service. It is
// configuration, set in the admin settings page or the environment. A copy in the repository
// would send the wrong template from another service, and it would publish an identifier. The
// repository is public.
public sealed class NoNotifyGuidInSourceTests
{
    private static readonly Regex GuidLiteral = new(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    // The made-up example id that the settings page shows in its format error message.
    private static readonly HashSet<string> AllowedExamples = new(StringComparer.OrdinalIgnoreCase)
    {
        "3fa85f64-5717-4562-b3fc-2c963f66afa6"
    };

    // Generated code, build output, front-end libraries, and content or seed data. Seed content
    // holds page and media ids that have nothing to do with Notify.
    private static readonly string[] SkippedFolders =
    [
        "bin", "obj", "Migrations", "wwwroot", "node_modules", "Seeding", "SeedContent", "Import"
    ];

    private static readonly string[] Extensions = [".cs", ".json", ".cshtml", ".yml", ".yaml"];

    private static string SrcRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "src"));

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(SrcRoot(), "*", SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !Path.GetRelativePath(SrcRoot(), f)
                .Split(Path.DirectorySeparatorChar)
                .Any(part => SkippedFolders.Contains(part, StringComparer.OrdinalIgnoreCase)));

    // Finds every GUID literal in a file that is about Notify: its path or its text names Notify.
    internal static IReadOnlyList<string> GuidsInNotifyFiles(IEnumerable<string> files, string root)
    {
        var found = new List<string>();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root, file);
            var text = File.ReadAllText(file);
            var aboutNotify = relative.Contains("notif", StringComparison.OrdinalIgnoreCase)
                              || text.Contains("notify", StringComparison.OrdinalIgnoreCase);
            if (!aboutNotify)
            {
                continue;
            }

            foreach (Match match in GuidLiteral.Matches(text))
            {
                if (!AllowedExamples.Contains(match.Value))
                {
                    found.Add($"{relative}: {match.Value}");
                }
            }
        }

        return found;
    }

    [Fact]
    public void NoFileAboutNotify_HoldsAGuidLiteral()
    {
        var found = GuidsInNotifyFiles(SourceFiles(), SrcRoot());

        Assert.True(found.Count == 0,
            "A GUID literal is in a file about Notify. Put Notify ids in configuration, not in the repository:\n"
            + string.Join("\n", found));
    }

    [Fact]
    public void NoAppSettingsNotifySection_HoldsAGuid()
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SrcRoot(), "appsettings*.json", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            using var doc = JsonDocument.Parse(
                File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var section in doc.RootElement.EnumerateObject()
                         .Where(p => p.Name.Contains("Notify", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (Match match in GuidLiteral.Matches(section.Value.GetRawText()))
                {
                    found.Add($"{Path.GetFileName(file)} {section.Name}: {match.Value}");
                }
            }
        }

        Assert.True(found.Count == 0, "A GUID is in a Notify settings section:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheScan_FindsAGuidInANotifyFile_AndIgnoresTheAllowedExample()
    {
        var dir = Directory.CreateTempSubdirectory("notify-guid-scan").FullName;
        try
        {
            var bad = Path.Combine(dir, "Template.cs");
            File.WriteAllText(bad, "// Notify\nvar id = \"11111111-2222-3333-4444-555555555555\";");
            var ok = Path.Combine(dir, "Example.cs");
            File.WriteAllText(ok, "// Notify\nvar e = \"3fa85f64-5717-4562-b3fc-2c963f66afa6\";");
            var unrelated = Path.Combine(dir, "Other.cs");
            File.WriteAllText(unrelated, "var id = \"11111111-2222-3333-4444-555555555555\";");

            var found = GuidsInNotifyFiles([bad, ok, unrelated], dir);

            var single = Assert.Single(found);
            Assert.Contains("Template.cs", single);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
