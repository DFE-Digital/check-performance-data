using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class DigestItemsMarkdownTests
{
    private const string Base = "https://cpd.example.gov.uk";

    private static DigestPageItem Item(Guid page, string title, string path, DateTime changedUtc) =>
        new(page, title, path, changedUtc);

    [Fact]
    public void Build_EscapesTitles()
    {
        var result = DigestItemsMarkdown.Build(
            [Item(Guid.NewGuid(), "[Evil](https://bad.example) *bold*", "/guidance/a", new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc))],
            Base);

        Assert.True(result.Sendable);
        Assert.DoesNotContain("[Evil](https://bad.example)", result.Markdown);
        Assert.Contains("(https://cpd.example.gov.uk/guidance/a)", result.Markdown);
    }

    [Fact]
    public void Build_OneBulletPerPage_NewestWins()
    {
        var page = Guid.NewGuid();
        var other = Guid.NewGuid();
        var result = DigestItemsMarkdown.Build(
        [
            Item(page, "Exclusions", "/a", new DateTime(2026, 3, 2, 9, 0, 0, DateTimeKind.Utc)),
            Item(other, "Attendance", "/b", new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc)),
            Item(page, "Exclusions", "/a", new DateTime(2026, 3, 4, 9, 0, 0, DateTimeKind.Utc))
        ], Base);

        var bullets = result.Markdown.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, bullets.Length);
        Assert.Contains("Exclusions", bullets[0]);
        Assert.Contains("4 March 2026", bullets[0]);
        Assert.Contains("Attendance", bullets[1]);
    }

    [Fact]
    public void Build_LinkOutsideTheLinkBase_IsRejected()
    {
        var result = DigestItemsMarkdown.Build(
            [Item(Guid.NewGuid(), "Page", "https://evil.example/x", new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc))],
            Base);

        Assert.False(result.Sendable);
        Assert.DoesNotContain("evil.example", result.Markdown);
    }

    [Fact]
    public void Build_NoItems_IsNotSendable()
    {
        var result = DigestItemsMarkdown.Build([], Base);

        Assert.False(result.Sendable);
        Assert.Equal(string.Empty, result.Markdown);
    }

    [Fact]
    public void Build_DateIsLondonDate()
    {
        // 23:30 UTC on 30 June is 00:30 on 1 July in London (summer time).
        var result = DigestItemsMarkdown.Build(
            [Item(Guid.NewGuid(), "Page", "/a", new DateTime(2026, 6, 30, 23, 30, 0, DateTimeKind.Utc))], Base);

        Assert.Contains("1 July 2026", result.Markdown);
        Assert.DoesNotContain("30 June", result.Markdown);
    }
}
