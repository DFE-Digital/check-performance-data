using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class TestEmailComposerTests
{
    private static RenderedTemplate Rendered(string subject = "Hello", string body = "Original body") =>
        new() { Subject = subject, Body = body };

    [Fact]
    public void Subject_IsPrefixedWithTest()
    {
        var composed = TestEmailComposer.Compose(Rendered(), "Jane Admin", DateTime.UtcNow, null);

        Assert.Equal("[TEST] Hello", composed.Subject);
    }

    [Fact]
    public void Subject_AlreadyPrefixed_IsPrefixedAgain()
    {
        var composed = TestEmailComposer.Compose(Rendered(subject: "[TEST] Hello"), "Jane Admin", DateTime.UtcNow, null);

        Assert.Equal("[TEST] [TEST] Hello", composed.Subject);
    }

    [Fact]
    public void Body_StartsWithInsetBanner_NamingSenderAndLondonTime_Bst()
    {
        var composed = TestEmailComposer.Compose(
            Rendered(), "Jane Admin", new DateTime(2026, 9, 23, 13, 5, 0, DateTimeKind.Utc), null);

        Assert.StartsWith("^ This is a test email", composed.Body, StringComparison.Ordinal);
        Assert.Contains("by Jane Admin at 2:05pm on 23 September 2026", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Body_StartsWithInsetBanner_NamingSenderAndLondonTime_Gmt()
    {
        var composed = TestEmailComposer.Compose(
            Rendered(), "Jane Admin", new DateTime(2026, 12, 1, 13, 5, 0, DateTimeKind.Utc), null);

        Assert.Contains("1:05pm on 1 December 2026", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Body_StatesNoSubscriberReceivedIt()
    {
        var composed = TestEmailComposer.Compose(Rendered(), "Jane Admin", DateTime.UtcNow, null);

        Assert.Contains("It was not sent to any subscriber.", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Body_KeepsOriginalBodyAfterARule()
    {
        var composed = TestEmailComposer.Compose(Rendered(body: "Original body"), "Jane Admin", DateTime.UtcNow, null);

        Assert.EndsWith("\n\n---\n\nOriginal body", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_EscapesSenderName()
    {
        var composed = TestEmailComposer.Compose(
            Rendered(), "[x](https://evil.example)", DateTime.UtcNow, null);

        Assert.DoesNotContain("[x](https://evil.example)", composed.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("](https://evil.example)", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_IncludesServiceLabel_WhenSet()
    {
        // The label is escaped like any other interpolated value (Banner_EscapesSenderName covers
        // why), so a hyphen in "Pre-production" survives as an escaped Markdown character rather
        // than literal text — Notify renders "\-" back to a plain hyphen for the reader.
        var composed = TestEmailComposer.Compose(Rendered(), "Jane Admin", DateTime.UtcNow, "Pre-production");

        Assert.Contains(
            $"through the {NotifyMarkdownEscaper.Escape("Pre-production")} GOV.UK Notify service",
            composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_OmitsServiceLabel_WhenNull()
    {
        var composed = TestEmailComposer.Compose(Rendered(), "Jane Admin", DateTime.UtcNow, null);

        Assert.DoesNotContain("through the", composed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_BlankSender_SaysAnAdministrator()
    {
        var composed = TestEmailComposer.Compose(Rendered(), "  ", DateTime.UtcNow, null);

        Assert.Contains("by an administrator at", composed.Body, StringComparison.Ordinal);
    }
}
