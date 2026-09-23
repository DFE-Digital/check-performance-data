using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// AC-E2: no GOV.UK Notify template id, reply-to id or API key may ever be written into src/ — every
// one of those values is per-environment configuration and belongs only in
// terraform/application/config/*.yml (ids) or Key Vault (the key). This guard scans the tracked
// source tree for the ids that ARE configured today and for the shape any future one would take.
public sealed class NotifyIdentifierLiteralGuardTests
{
    private static readonly Regex GuidRegex = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    // (TemplateId|ReplyToId|ReplyTo) followed eventually by a GUID, or a GUID followed eventually by
    // one of those names, on the same line — catches both `TemplateId = "<guid>"` and YAML's
    // `Notify__XTemplateId: <guid>` shapes without depending on the separator between them.
    private static readonly Regex NamedIdRegex = new(
        @"(TemplateId|ReplyToId|ReplyTo)\W.*[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}" +
        @"|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}.*(TemplateId|ReplyToId|ReplyTo)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // A Notify API key is "name-<service uuid>-<secret uuid>": two GUIDs back to back.
    private static readonly Regex ApiKeyShapedRegex = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}-" +
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    private static readonly string[] ScannedExtensions =
        [".cs", ".cshtml", ".json", ".yml", ".yaml", ".js", ".ts", ".config", ".xml"];

    private static readonly string[] ExcludedSegments = ["bin", "obj", "node_modules", "wwwroot/lib"];

    // --- Self-test: fail closed if the matchers ever stop matching, rather than silently passing
    // every file because a regex broke. Run first, against synthetic data built at runtime so it
    // can never accidentally match nothing because a hard-coded sample went stale. ---

    [Fact]
    public void Matchers_SelfTest_TripOnKnownBadSamples()
    {
        var guid1 = Guid.NewGuid().ToString();
        var guid2 = Guid.NewGuid().ToString();

        Assert.Matches(NamedIdRegex, $"TemplateId = \"{guid1}\"");
        Assert.Matches(NamedIdRegex, $"Notify__GenericEmailTemplateId: {guid1}");
        Assert.Matches(NamedIdRegex, $"var replyTo = \"{guid1}\"; // ReplyToId");
        Assert.Matches(ApiKeyShapedRegex, $"my-service-{guid1}-{guid2}");
        Assert.Matches(GuidRegex, guid1);
    }

    [Fact]
    public void TerraformConfig_YieldsNotifyIdsToCheck()
    {
        var harvested = HarvestConfiguredNotifyIds();

        Assert.NotEmpty(harvested);
    }

    [Fact]
    public void Src_ContainsNoNotifyIdFromAnyEnvironmentConfig()
    {
        var harvested = HarvestConfiguredNotifyIds();
        var offenders = new List<string>();

        foreach (var file in EnumerateScannedFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var id in harvested)
                {
                    if (lines[i].Contains(id, StringComparison.OrdinalIgnoreCase))
                    {
                        // File:line only — never the matched value itself (secret hygiene).
                        offenders.Add($"{RelativePath(file)}:{i + 1}");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, $"Notify identifier(s) from terraform config found in src/ at: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Src_HasNoGuidLiteralOnALineNamingATemplateOrReplyToId()
    {
        var offenders = new List<string>();

        foreach (var file in EnumerateScannedFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (NamedIdRegex.IsMatch(lines[i]))
                {
                    offenders.Add($"{RelativePath(file)}:{i + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0, $"A template/reply-to id literal was found at: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Src_HasNoNotifyApiKeyShapedLiteral()
    {
        var offenders = new List<string>();

        foreach (var file in EnumerateScannedFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (ApiKeyShapedRegex.IsMatch(lines[i]))
                {
                    offenders.Add($"{RelativePath(file)}:{i + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0, $"A GOV.UK Notify API-key-shaped literal was found at: {string.Join(", ", offenders)}");
    }

    // --- helpers ---

    private static IEnumerable<string> HarvestConfiguredNotifyIds()
    {
        var configDir = Path.Combine(RepoRoot(), "terraform", "application", "config");
        var harvestRegex = new Regex(
            @"^Notify__\w*(TemplateId|ReplyToId):\s*([0-9a-fA-F-]{36})\s*$",
            RegexOptions.Compiled | RegexOptions.Multiline);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(configDir, "*.yml"))
        {
            foreach (Match match in harvestRegex.Matches(File.ReadAllText(file)))
            {
                ids.Add(match.Groups[2].Value);
            }
        }

        return ids;
    }

    private static IEnumerable<string> EnumerateScannedFiles()
    {
        var srcDir = Path.Combine(RepoRoot(), "src");
        foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (!ScannedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;

            var normalised = file.Replace('\\', '/');
            if (ExcludedSegments.Any(segment => normalised.Contains($"/{segment}/", StringComparison.OrdinalIgnoreCase))) continue;

            yield return file;
        }
    }

    private static string RelativePath(string file) => Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');

    private static string RepoRoot([CallerFilePath] string testFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(testFile)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Makefile")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            throw new InvalidOperationException("Could not locate repository root from test file path.");
        }

        return dir.FullName;
    }
}
