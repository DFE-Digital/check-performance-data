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
}
