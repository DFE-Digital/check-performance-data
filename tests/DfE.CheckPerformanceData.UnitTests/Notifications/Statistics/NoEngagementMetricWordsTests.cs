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

    [Fact]
    public void RegexSelfTest()
    {
        Assert.True(BannedWords.IsMatch("Open rate"));
        Assert.True(BannedWords.IsMatch("clicks"));
        Assert.True(BannedWords.IsMatch("click-through"));
        Assert.False(BannedWords.IsMatch("opened"));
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

        foreach (var folder in ViewFolders)
        {
            var dir = Path.Combine(webRoot, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;

            foreach (var file in Directory.GetFiles(dir, "*.cshtml", SearchOption.AllDirectories))
            {
                CollectHits(file, StripMarkupComments(StripAttributes(File.ReadAllText(file))), hits);
            }
        }

        foreach (var relative in SingleFiles)
        {
            var file = Path.Combine(webRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file)) continue;
            CollectHits(file, StripMarkupComments(StripAttributes(File.ReadAllText(file))), hits);
        }

        Assert.True(hits.Count == 0, "Engagement-metric wording found:\n" + string.Join('\n', hits));
    }

    [Fact]
    public void NoNotificationCodeStringLiteral_MentionsEngagementMetrics()
    {
        var root = FindSolutionRoot(AppContext.BaseDirectory);
        var hits = new List<string>();
        var stringLiteral = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"", RegexOptions.Compiled);

        foreach (var folder in CodeFolders)
        {
            var dir = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;

            foreach (var file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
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
        }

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
