using DfE.CheckPerformanceData.Application.WindowManagement;

namespace DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;

public class WindowNameConfirmationTests
{
    private const string Title = "KS4 June 2026";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_name_is_missing(string? typed) =>
        Assert.Equal(WindowNameCheck.Missing, WindowNameConfirmation.Check(typed, Title));

    [Theory]
    [InlineData("KS4 June 2026")]
    [InlineData("  KS4 June 2026  ")]
    public void The_exact_name_matches_with_white_space_at_each_end_removed(string typed) =>
        Assert.Equal(WindowNameCheck.Matches, WindowNameConfirmation.Check(typed, Title));

    [Fact]
    public void White_space_at_each_end_of_the_title_is_removed_too() =>
        Assert.Equal(WindowNameCheck.Matches, WindowNameConfirmation.Check(Title, " " + Title + " "));

    [Theory]
    [InlineData("ks4 june 2026")]
    [InlineData("KS4 June")]
    [InlineData("KS4  June 2026")]
    public void Any_other_name_does_not_match(string typed) =>
        Assert.Equal(WindowNameCheck.Mismatch, WindowNameConfirmation.Check(typed, Title));
}
