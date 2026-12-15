using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// A Markdown placeholder value is built by the service, which escapes each title and checks each
/// link. The renderer checks the value again: every inline link must pass the link check, and the
/// value must not hold an angle bracket or a link reference definition. A value that fails
/// is left out and the email is not sendable.
/// </summary>
public class EmailTemplateRendererMarkdownCheckTests
{
    private const string Base = "https://cpd.example.gov.uk";
    private const string UnsubscribeLink = "https://cpd.example.gov.uk/notifications/unsubscribe/abc";

    private static RenderedTemplate Render(string digestItems, string? linkBase = Base) =>
        EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageDigest, "Changed", "{{DigestItems}}",
            new Dictionary<string, string?> { ["DigestItems"] = digestItems, ["UnsubscribeUrl"] = UnsubscribeLink },
            linkBase);

    [Theory]
    [InlineData("* [Exclusions](https://evil.example/a) (changed 4 March 2026)")]
    [InlineData("* [Exclusions](//evil.example/a) (changed 4 March 2026)")]
    [InlineData("* [Exclusions](javascript:alert(1)) (changed 4 March 2026)")]
    [InlineData("* [A](https://cpd.example.gov.uk/a)\n* [B](https://evil.example/b)")]
    [InlineData("* <https://evil.example/a>")]
    [InlineData("* [Exclusions][1]\n\n[1]: https://evil.example/a")]
    [InlineData("* <a href=\"https://evil.example/\">Exclusions</a>")]
    public void AValueWithAnUnsafeLink_IsLeftOut_AndRejected(string value)
    {
        var rendered = Render(value);

        Assert.Contains("DigestItems", rendered.RejectedLinks);
        Assert.DoesNotContain("evil.example", rendered.Body);
        Assert.DoesNotContain("javascript", rendered.Body);
    }

    [Fact]
    public void TheBuiltList_WithMarkdownCharactersInTitles_PassesUnchanged()
    {
        var list = DigestItemsMarkdown.Build(
        [
            new DigestPageItem(Guid.NewGuid(), "Tables [draft] (v2) <new> \\ ](https://evil.example/)", "/guidance/tables",
                new DateTime(2026, 3, 4, 9, 0, 0, DateTimeKind.Utc)),
            new DigestPageItem(Guid.NewGuid(), "Exclusions", "/guidance/exclusions",
                new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc))
        ], Base);
        Assert.True(list.Sendable);

        var rendered = Render(list.Markdown);

        Assert.Empty(rendered.RejectedLinks);
        Assert.StartsWith(list.Markdown, rendered.Body);
    }

    [Theory]
    [InlineData(Base)]
    [InlineData(null)]
    public void TheSampleValue_PassesWithAndWithoutALinkBase(string? linkBase)
    {
        var values = EmailTemplateCatalogue.SampleValues(EmailTemplateTriggers.PageDigest, linkBase);

        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageDigest, "Changed", "{{DigestItems}}", values, linkBase);

        Assert.DoesNotContain("DigestItems", rendered.RejectedLinks);
        Assert.StartsWith(values["DigestItems"]!, rendered.Body);
    }
}
