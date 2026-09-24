using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotifyMarkdownConformanceTests
{
    [Theory]
    [InlineData("This is **bold**", "bold text (**like this**)")]
    [InlineData("__bold__", "bold text (**like this**)")]
    [InlineData("an *emphasised* word", "italic text (*like this* or _like this_)")]
    [InlineData("an _emphasised_ word", "italic text (*like this* or _like this_)")]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", "a table")]
    [InlineData("<b>x</b>", "HTML tags (like <b>)")]
    [InlineData("<br/>", "HTML tags (like <b>)")]
    public void FindUnsupported_FlagsTheConstruct(string body, string expectedMessageFragment)
    {
        var found = NotifyMarkdownConformance.FindUnsupported(body);

        Assert.Contains(found, m => m.Contains(expectedMessageFragment, StringComparison.Ordinal));
    }

    [Fact]
    public void FindUnsupported_FlagsAnImage_AndDoesNotAlsoFlagItAsALink()
    {
        var found = NotifyMarkdownConformance.FindUnsupported("![logo](https://x.gov.uk/l.png)");

        Assert.Contains(found, m => m.Contains("images", StringComparison.Ordinal));
        Assert.DoesNotContain(found, m => m.Contains("HTML tags", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("* bullet one\n* bullet two")]
    [InlineData("- bullet")]
    [InlineData("# Heading")]
    [InlineData("## Sub")]
    [InlineData("---")]
    [InlineData("^ inset")]
    [InlineData("1. step")]
    [InlineData("[link](https://example.gov.uk/a_b_c)")]
    [InlineData("https://example.gov.uk/some_path_here")]
    [InlineData("((page_title)) changed")]
    [InlineData("snake_case_word")]
    [InlineData("2 * 3 * 4")]
    [InlineData("5 < 6 and 7 > 3")]
    public void FindUnsupported_DoesNotFlagSupportedOrBenignText(string body)
    {
        Assert.Empty(NotifyMarkdownConformance.FindUnsupported(body));
    }

    [Fact]
    public void FindUnsupported_Null_ReturnsEmpty()
    {
        Assert.Empty(NotifyMarkdownConformance.FindUnsupported(null));
    }

    [Fact]
    public void FindUnsupported_Deduplicates()
    {
        var found = NotifyMarkdownConformance.FindUnsupported("**one** and **two**");

        Assert.Single(found, m => m.Contains("bold text", StringComparison.Ordinal));
    }

    [Fact]
    public void FindUnsupported_BoldIsNotAlsoReportedAsItalics()
    {
        var found = NotifyMarkdownConformance.FindUnsupported("This is **bold**");

        Assert.DoesNotContain(found, m => m.Contains("italic text", StringComparison.Ordinal));
    }

    [Fact]
    public void FindUnsupported_PlaceholderAndUrlSpansAreRemovedBeforeScanning_SoUnderscoresDoNotFalsePositive()
    {
        var body = "{{Page_Title}} changed. See [it](https://example.gov.uk/a_page_b) or https://example.gov.uk/another_page_here";

        Assert.Empty(NotifyMarkdownConformance.FindUnsupported(body));
    }
}
