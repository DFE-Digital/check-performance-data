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
        new object[] { "https://cpd.example.gov.uk/x(y)", "https://cpd.example.gov.uk/", false }
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TryCheck_FollowsTheRuleTable(string? value, string? baseUrl, bool expectedAllowed)
    {
        var allowed = EmailLinkGuard.TryCheck(value, baseUrl, out _);

        Assert.Equal(expectedAllowed, allowed);
    }
}
