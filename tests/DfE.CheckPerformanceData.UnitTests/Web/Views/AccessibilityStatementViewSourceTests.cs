using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

public sealed class AccessibilityStatementViewSourceTests
{
    private const string BlockKey = "accessibility-v2";
    private const string SupersededBlockKey = "accessibility";
    private const string Heading = "Accessibility statement for Check Performance Data";

    private static readonly string Statement = File.ReadAllText(Path.Combine(
        RepoRoot(), "src", "DfE.CheckPerformanceData.Web", "Views", "Accessibility", "Index.cshtml"));

    [Fact]
    public void The_statement_is_seeded_under_the_new_block_key()
    {
        Assert.Contains($"key = \"{BlockKey}\"", Statement);
        Assert.DoesNotContain($"key = \"{SupersededBlockKey}\"", Statement);
    }

    [Theory]
    [InlineData("to be updated")]
    [InlineData("to be confirmed")]
    public void The_statement_has_no_placeholder_text(string placeholder)
        => Assert.DoesNotContain(placeholder, Statement, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void The_statement_gives_a_compliance_status_against_wcag_2_2_aa()
    {
        Assert.Contains(
            "compliant with the Web Content Accessibility Guidelines version 2.2 AA standard", Statement);
        Assert.DoesNotContain("WCAG 2.1", Statement);
    }

    [Fact]
    public void The_statement_does_not_send_users_to_the_contact_form()
    {
        Assert.DoesNotContain("contact link", Statement, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"\"/contact\"\"", Statement);
    }

    [Theory]
    [InlineData("Feedback and contact information")]
    [InlineData("Compliance status")]
    [InlineData("How we tested this service")]
    [InlineData("Preparation of this accessibility statement")]
    public void The_statement_has_each_required_section(string sectionHeading)
        => Assert.Matches($"<h[2-3][^>]*>{Regex.Escape(sectionHeading)}</h[2-3]>", Statement);

    [Fact]
    public void The_page_title_matches_the_one_h1()
    {
        Assert.Contains($"ViewData[\"Title\"] = \"{Heading}\";", Statement);
        Assert.Single(Regex.Matches(Statement, "<h1[ >]"));
        Assert.Contains($">{Heading}</h1>", Statement);
    }

    [Fact]
    public void The_statement_does_not_skip_a_heading_level()
    {
        var levels = Regex.Matches(Statement, "<h([1-6])[ >]")
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();

        Assert.NotEmpty(levels);
        for (var i = 1; i < levels.Count; i++)
        {
            Assert.True(
                levels[i] <= levels[i - 1] + 1,
                $"Heading {i + 1} goes from h{levels[i - 1]} to h{levels[i]}.");
        }
    }

    private static string RepoRoot([CallerFilePath] string path = "")
        => Path.GetFullPath(Path.Combine(path, "..", "..", "..", "..", ".."));
}
