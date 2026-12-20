using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

/// <summary>
/// GOV.UK Notify records neither whether an email was read nor which links in it were followed, so
/// nothing in the notifications module may claim otherwise. Scans every view and string literal that
/// could reach a screen for the words that would imply it does.
/// </summary>
public sealed class NoEngagementMetricWordsTests
{
    private static readonly Regex BannedWords = new(
        @"(?i)\bopen[\s-]?rates?\b|\bopens\b|\bclicks?\b|click[\s-]?through",
        RegexOptions.Compiled);

    private static readonly string[] ViewFolders =
    [
        "Views/NotificationStats",
        "Views/Notifications",
        "Views/Shared/Charts",
        "Views/EmailTemplatesAdmin",
        "Views/EmailTemplateTestSend",
        "Views/NotificationSuppressions",
        "Views/MailingListAdmin",
        "Views/NotificationRules",
        "Views/NotificationSends",
        "Views/EmailLog",
    ];

    private static readonly string[] SingleFiles =
    [
        "Views/PageTreeAdmin/PublishAndNotify.cshtml",
        "Views/Shared/ContentPages/Widgets/_Subscribe.cshtml",
    ];

    private static readonly string[] CodeFolders =
    [
        "src/DfE.CheckPerformanceData.Web/Models/Notifications",
        "src/DfE.CheckPerformanceData.Application/Notifications",
        "src/DfE.CheckPerformanceData.Persistence/Notifications",
        "src/DfE.CheckPerformanceData.Infrastructure/Notify",
    ];

    // Controllers and chart view models live alongside every other controller/view-model in their
    // folder, so they are matched by name pattern within it rather than by taking the whole folder
    // (which holds plenty of code this scan has no business reading).
    private static readonly (string Folder, string Pattern)[] CodeFilePatterns =
    [
        ("src/DfE.CheckPerformanceData.Web/Controllers", "Notification*.cs"),
        ("src/DfE.CheckPerformanceData.Web/Controllers/ViewModels", "*Chart*.cs"),
    ];

    // A floor, not an exact count: catches the scan silently covering nothing (a renamed folder,
    // or FindSolutionRoot resolving to the wrong ancestor) without pinning to a number that moves
    // every time a file is added. Comfortably below the current counts on both sides.
    private const int MinimumViewFiles = 20;
    private const int MinimumCodeFiles = 30;

    [Fact]
    public void RegexSelfTest()
    {
        Assert.Matches(BannedWords, "Open rate");
        Assert.Matches(BannedWords, "clicks");
        Assert.Matches(BannedWords, "click-through");
        Assert.DoesNotMatch(BannedWords, "opened");
    }

    [Fact]
    public void StrippingDataAttributes_DoesNotTripOnGdsDoubleClickGuards()
    {
        var line = "<button data-prevent-double-click=\"true\">Publish</button>";
        var stripped = StripAttributes(line);
        Assert.DoesNotContain("click", stripped, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoNotificationView_MentionsEngagementMetrics()
    {
        var root = FindSolutionRoot(AppContext.BaseDirectory);
        var webRoot = Path.Combine(root, "src", "DfE.CheckPerformanceData.Web");
        var hits = new List<string>();
        var scanned = 0;

        foreach (var folder in ViewFolders)
        {
            var dir = Path.Combine(webRoot, folder.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(Directory.Exists(dir), $"Expected view folder not found: {dir}");

            foreach (var file in Directory.GetFiles(dir, "*.cshtml", SearchOption.AllDirectories))
            {
                scanned++;
                CollectHits(file, StripMarkupComments(StripAttributes(File.ReadAllText(file))), hits);
            }
        }

        foreach (var relative in SingleFiles)
        {
            var file = Path.Combine(webRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(file), $"Expected view file not found: {file}");
            scanned++;
            CollectHits(file, StripMarkupComments(StripAttributes(File.ReadAllText(file))), hits);
        }

        Assert.True(scanned >= MinimumViewFiles,
            $"Only scanned {scanned} view files, expected at least {MinimumViewFiles} — the scan may be covering nothing.");
        Assert.True(hits.Count == 0, "Engagement-metric wording found:\n" + string.Join('\n', hits));
    }

    [Fact]
    public void NoNotificationCodeStringLiteral_MentionsEngagementMetrics()
    {
        var root = FindSolutionRoot(AppContext.BaseDirectory);
        var hits = new List<string>();
        var stringLiteral = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"", RegexOptions.Compiled);
        var scanned = 0;

        void ScanFile(string file)
        {
            scanned++;
            var text = File.ReadAllText(file);
            var lineNumber = 0;
            foreach (var line in text.Split('\n'))
            {
                lineNumber++;
                foreach (Match literal in stringLiteral.Matches(line))
                {
                    if (BannedWords.IsMatch(literal.Value))
                    {
                        hits.Add($"{file}:{lineNumber}: {literal.Value}");
                    }
                }
            }
        }

        foreach (var folder in CodeFolders)
        {
            var dir = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(Directory.Exists(dir), $"Expected code folder not found: {dir}");

            foreach (var file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                ScanFile(file);
            }
        }

        foreach (var (folder, pattern) in CodeFilePatterns)
        {
            var dir = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(Directory.Exists(dir), $"Expected code folder not found: {dir}");

            var matches = Directory.GetFiles(dir, pattern);
            Assert.True(matches.Length > 0, $"Expected at least one file matching {pattern} in {dir}.");
            foreach (var file in matches)
            {
                ScanFile(file);
            }
        }

        Assert.True(scanned >= MinimumCodeFiles,
            $"Only scanned {scanned} code files, expected at least {MinimumCodeFiles} — the scan may be covering nothing.");
        Assert.True(hits.Count == 0, "Engagement-metric wording found:\n" + string.Join('\n', hits));
    }

    private static void CollectHits(string file, string text, List<string> hits)
    {
        var lineNumber = 0;
        foreach (var line in text.Split('\n'))
        {
            lineNumber++;
            if (BannedWords.IsMatch(line))
            {
                hits.Add($"{file}:{lineNumber}: {line.Trim()}");
            }
        }
    }

    // Strips both GDS/data-* attributes (e.g. data-prevent-double-click="true") and the RZ1023
    // trap's kind of raw @Html.Raw-built attribute text, so a legitimate attribute value never
    // trips the content guard.
    private static string StripAttributes(string html) =>
        Regex.Replace(html, "data-[a-z-]+=\"[^\"]*\"", string.Empty, RegexOptions.IgnoreCase);

    private static string StripMarkupComments(string html) =>
        Regex.Replace(Regex.Replace(html, @"@\*.*?\*@", string.Empty, RegexOptions.Singleline),
            "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static string FindSolutionRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            if (dir.GetFiles("*.slnx").Length > 0 || dir.GetDirectories("src").Length > 0)
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Could not locate solution root from {startDir} (no .slnx or src/ found in any ancestor).");
    }
}
