using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

// Contextual help is visible when the question appears. The disclosure stays so a user can
// collapse it, and the help text keeps coming from the flow file.
public sealed class QuestionHelpViewSourceTests
{
    private static string ViewSource()
        => File.ReadAllText(Path.Combine(
            RepoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "Journey", "_Question.cshtml"));

    [Fact]
    public void The_help_panel_is_open_by_default()
    {
        var view = ViewSource();
        var detailsStart = view.IndexOf("<details class=\"govuk-details", StringComparison.Ordinal);

        Assert.True(detailsStart >= 0, "the help panel must be a <details class=\"govuk-details…\"> element");
        var openingTag = view[detailsStart..view.IndexOf('>', detailsStart)];

        Assert.Matches(@"<details[^>]*\sopen(?:\s|$)", openingTag);
    }

    [Fact]
    public void The_help_panel_stays_a_native_disclosure()
    {
        var view = ViewSource();

        Assert.Contains("<summary class=\"govuk-details__summary\">", view);
        Assert.Contains("govuk-details__summary-text", view);
    }

    [Fact]
    public void The_help_title_and_text_still_come_from_the_flow()
    {
        var view = ViewSource();

        Assert.Contains("@Model.Question.QuestionHelpTitle", view);
        Assert.Contains("@Html.Raw(@Model.Question.QuestionHelpText)", view);
    }

    [Fact]
    public void The_question_partial_adds_no_script()
        => Assert.DoesNotMatch("<script", ViewSource());

    private static string RepoRoot
    {
        get
        {
            var thisFile = ThisFilePath();
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", ".."));
        }
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
