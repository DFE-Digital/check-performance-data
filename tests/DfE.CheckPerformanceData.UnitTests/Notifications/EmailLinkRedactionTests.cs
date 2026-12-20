using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

// The email log keeps no live link: the token in a confirm, preferences or unsubscribe link is
// replaced by a fixed marker before the row is written.
public sealed class EmailLinkRedactionTests
{
    private const string Token = "AbC123_-xYz0987654321AbC123_-xYz0987654321q";

    [Theory]
    [InlineData("https://cpd.example.gov.uk/notifications/confirm/{0}", "https://cpd.example.gov.uk/notifications/confirm/[redacted]")]
    [InlineData("/notifications/preferences/{0}", "/notifications/preferences/[redacted]")]
    [InlineData("/notifications/unsubscribe/{0}", "/notifications/unsubscribe/[redacted]")]
    [InlineData("/Notifications/Unsubscribe/{0}", "/Notifications/Unsubscribe/[redacted]")]
    [InlineData("/notifications/preferences/{0}/pages/1/stop", "/notifications/preferences/[redacted]/pages/1/stop")]
    public void ATokenLink_KeepsItsPath_AndLosesItsToken(string format, string expected)
    {
        Assert.Equal(expected, EmailLinkRedaction.Redact(string.Format(format, Token)));
    }

    [Fact]
    public void EveryLinkInAMarkdownBody_IsMasked()
    {
        var body = $"[Manage](https://x.test/notifications/preferences/{Token}) or " +
                   $"[stop](https://x.test/notifications/unsubscribe/{Token}).";

        var redacted = EmailLinkRedaction.Redact(body);

        Assert.DoesNotContain(Token, redacted);
        Assert.Equal(
            "[Manage](https://x.test/notifications/preferences/[redacted]) or " +
            "[stop](https://x.test/notifications/unsubscribe/[redacted]).",
            redacted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Plain words with /notifications and https://x.test/page")]
    [InlineData("/notifications/unsubscribe/")]
    [InlineData("/notifications/unsubscribe/[redacted]")]
    [InlineData("https://x.test/notifications/confirm/sample")]
    public void TextWithNoToken_IsKeptAsItIs(string? text)
    {
        Assert.Equal(text, EmailLinkRedaction.Redact(text));
    }

    [Fact]
    public void HoldsMaskedLink_IsTrueOnlyForAMaskedTokenLink()
    {
        Assert.True(EmailLinkRedaction.HoldsMaskedLink("see /notifications/confirm/[redacted] now"));
        Assert.False(EmailLinkRedaction.HoldsMaskedLink($"see /notifications/confirm/{Token} now"));
        Assert.False(EmailLinkRedaction.HoldsMaskedLink("[redacted]"));
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(null));
    }

    [Fact]
    public void Fill_PutsAFreshTokenIntoEveryMaskedLinkOfOneKind()
    {
        var text = "a /notifications/unsubscribe/[redacted] b https://x.test/notifications/unsubscribe/[redacted] " +
                   "c /notifications/preferences/[redacted]";

        var filled = EmailLinkRedaction.Fill(text, EmailLinkRedaction.UnsubscribePrefix, "NEW");

        Assert.Equal(
            "a /notifications/unsubscribe/NEW b https://x.test/notifications/unsubscribe/NEW " +
            "c /notifications/preferences/[redacted]",
            filled);
    }

    [Theory]
    [InlineData("/notifications/unsubscribe/AbC123%2D%5FxYz0987654321AbC123_-xYz0987654321q")]
    [InlineData("/notifications/confirm/AbC123_-xYz0987654321AbC123_-xYz0987654321q%3D")]
    public void ATokenWithPercentEncodedCharacters_IsMaskedWhole(string link)
    {
        var redacted = EmailLinkRedaction.Redact(link)!;

        Assert.EndsWith("/[redacted]", redacted);
        Assert.DoesNotContain("%", redacted);
        Assert.DoesNotContain("xYz09876", redacted);
    }

    [Theory]
    [InlineData("[a](https://cpd.example/notifications/preferences/[redacted])", "https://cpd.example", true)]
    [InlineData("[a](HTTPS://CPD.example/notifications/unsubscribe/[redacted]) x", "https://cpd.example/", true)]
    [InlineData("go to /notifications/confirm/[redacted]", null, true)]
    [InlineData("no masked link at https://other.example/page", "https://cpd.example", true)]
    [InlineData("[a](https://old.example/notifications/preferences/[redacted])", "https://cpd.example", false)]
    [InlineData("[a](https://cpd.example.evil.test/notifications/preferences/[redacted])", "https://cpd.example", false)]
    [InlineData("[a](https://x.test/?u=https://cpd.example/notifications/preferences/[redacted])", "https://cpd.example", false)]
    [InlineData("[a](https://cpd.example/r?to=/notifications/preferences/[redacted])", "https://cpd.example", false)]
    [InlineData("[a](/notifications/preferences/[redacted])", "https://cpd.example", false)]
    [InlineData("[a](https://cpd.example/notifications/preferences/[redacted])", null, false)]
    public void MaskedLinksAreUnder_AcceptsOnlyLinksStartingWithTheBase(string text, string? baseUrl, bool expected)
    {
        Assert.Equal(expected, EmailLinkRedaction.MaskedLinksAreUnder(text, baseUrl));
    }

    // The same rule finds a token for a preferences link as for any token link: any case of the
    // path, and a percent-encoded character counts as part of the token.
    [Theory]
    [InlineData("https://cpd.example/NOTIFICATIONS/Preferences/{0}")]
    [InlineData("https://cpd.example/notifications/preferences/{0}?x=1")]
    public void PreferencesTokensIn_FindsALinkInAnyCase(string format)
    {
        Assert.Equal([Token], EmailLinkRedaction.PreferencesTokensIn(string.Format(format, Token)));
    }

    [Fact]
    public void PreferencesTokensIn_ReadsAPercentEncodedCharacterAsItsLetter()
    {
        var encoded = "%41" + Token[1..];

        Assert.Equal([Token], EmailLinkRedaction.PreferencesTokensIn("/notifications/preferences/" + encoded));
    }

    [Fact]
    public void PreferencesTokensIn_IgnoresOtherTokenLinks()
    {
        Assert.Empty(EmailLinkRedaction.PreferencesTokensIn($"/notifications/unsubscribe/{Token}"));
    }
}
