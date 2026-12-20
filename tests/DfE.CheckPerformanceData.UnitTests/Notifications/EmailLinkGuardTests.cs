using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailLinkGuardTests
{
    [Fact]
    public void Absolute_JoinsBaseAndPath()
    {
        Assert.Equal(
            "https://cpd.example.gov.uk/guidance/x",
            EmailLinkGuard.Absolute("/guidance/x", "https://cpd.example.gov.uk/"));
    }

    [Fact]
    public void Absolute_WithNoBase_ReturnsThePath()
    {
        Assert.Equal("/guidance/x", EmailLinkGuard.Absolute("/guidance/x", null));
    }

    public static IEnumerable<object[]> Cases => new List<object[]>
    {
        // value, base, expectedAllowed
        new object[] { "https://cpd.example.gov.uk/x", "https://cpd.example.gov.uk/", true },
        new object[] { "https://evil.example/x", "https://cpd.example.gov.uk/", false },
        new object[] { "http://cpd.example.gov.uk/x", "https://cpd.example.gov.uk/", false },
        new object[] { "https://cpd.example.gov.uk:8443/x", "https://cpd.example.gov.uk/", false },
        new object[] { "//evil.example/x", "https://cpd.example.gov.uk/", false },
        new object[] { "javascript:alert(1)", "https://cpd.example.gov.uk/", false },
        new object[] { "/guidance/x", null!, true },
        new object[] { "//evil.example/x", null!, false },
        new object[] { "https://cpd.example.gov.uk/x", null!, false },
        new object[] { "", "https://cpd.example.gov.uk/", false },
        new object[] { null!, "https://cpd.example.gov.uk/", false },
        new object[] { "https://cpd.example.gov.uk/x y", "https://cpd.example.gov.uk/", false },
        new object[] { "https://cpd.example.gov.uk/x(y)", "https://cpd.example.gov.uk/", false },
        // Browsers normalise a backslash to a forward slash, so "/\evil.example/x" becomes the
        // protocol-relative "//evil.example/x" once rendered — a root-relative path must not be
        // able to smuggle one past the no-base branch.
        new object[] { "/\\evil.example/x", null!, false },
        new object[] { "/\\evil.example/x", "https://cpd.example.gov.uk/", false },
        // A zero-width space is invisible in an email client but still parses as part of the URL,
        // and could be used to break up a host a reviewer would otherwise recognise as safe.
        // Written as an escape rather than the raw character so it stays visible in source and an
        // editor cannot silently "tidy" it away.
        new object[] { "/guid\u200Bance/x", null!, false },
        // The base must be a web address. A misconfigured base of another scheme allows nothing.
        // A non-blank base that is not an absolute address is a misconfiguration: fail closed
        // rather than falling back to the no-base rule that allows a root-relative path.
        new object[] { "/guidance/x", "not a url", false },
        new object[] { "/guidance/x", "/relative/base", false },
        new object[] { "ftp://cpd.example.gov.uk/x", "ftp://cpd.example.gov.uk/", false },
        new object[] { "file://cpd.example.gov.uk/x", "file://cpd.example.gov.uk/", false }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TryCheck_FollowsTheRuleTable(string? value, string? baseUrl, bool expectedAllowed)
    {
        var allowed = EmailLinkGuard.TryCheck(value, baseUrl, out _);

        Assert.Equal(expectedAllowed, allowed);
    }

    // "https://user:pass@host/" has the right scheme, host and port, but a mail client may show the
    // part before the "@" as if it were the site, so a link with user info is never allowed.
    [Theory]
    [InlineData("https://cpd.example.gov.uk@cpd.example.gov.uk/x")]
    [InlineData("https://user:secret@cpd.example.gov.uk/x")]
    [InlineData("https://www.gov.uk:login@cpd.example.gov.uk/x")]
    public void TryCheck_RejectsAUriCarryingUserInfo_EvenWhenSchemeHostAndPortMatch(string value)
    {
        Assert.False(EmailLinkGuard.TryCheck(value, "https://cpd.example.gov.uk/", out _));
    }

    // A tag character is invisible and lies above U+FFFF, so only a Rune-based test sees it.
    [Theory]
    [InlineData("https://cpd.example.gov.uk/x\U000E0041")]
    [InlineData("https://cpd.example.gov.uk/\U000E0001x")]
    [InlineData("https://cpd.example.gov.uk/x\U0001D173")]
    [InlineData("https://cpd.example.gov.uk/x​")]
    public void TryCheck_RejectsAHiddenCharacter_IncludingOnesAboveTheBasicPlane(string value)
    {
        Assert.False(EmailLinkGuard.TryCheck(value, "https://cpd.example.gov.uk/", out _));
    }

    // A base copied from a settings page can carry white space. It is trimmed, not a reason to refuse every link.
    [Theory]
    [InlineData(" https://cpd.example.gov.uk/ ")]
    [InlineData("https://cpd.example.gov.uk\t")]
    public void ABaseWithSurroundingWhiteSpace_IsTrimmed(string baseUrl)
    {
        Assert.Equal("https://cpd.example.gov.uk/x", EmailLinkGuard.Absolute("/x", baseUrl));
        Assert.True(EmailLinkGuard.TryCheck("https://cpd.example.gov.uk/x", baseUrl, out var normalised));
        Assert.Equal("https://cpd.example.gov.uk/x", normalised);
    }
}
