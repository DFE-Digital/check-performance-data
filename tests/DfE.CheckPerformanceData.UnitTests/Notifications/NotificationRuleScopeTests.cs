using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationRuleScopeTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("  ", "")]
    [InlineData("/", "")]
    [InlineData("guidance", "guidance")]
    [InlineData("/Guidance/", "guidance")]
    [InlineData("guidance/ks4-window", "guidance/ks4-window")]
    public void Normalise_AcceptsAndCanonicalises(string? input, string expected) =>
        Assert.Equal(expected, NotificationRuleScope.Normalise(input));

    [Theory]
    [InlineData("guid ance")]
    [InlineData("guidance//ks4")]
    [InlineData("../etc")]
    [InlineData("guidance/-x")]
    [InlineData("guidance?x=1")]
    [InlineData("-guidance")]
    public void Normalise_RejectsMalformedPaths(string input) =>
        Assert.Null(NotificationRuleScope.Normalise(input));

    [Fact]
    public void Normalise_RejectsAPathOverTheLengthLimit() =>
        Assert.Null(NotificationRuleScope.Normalise(new string('a', 2049)));

    [Theory]
    [InlineData("", "anything", true)]
    [InlineData("guidance", "guidance", true)]
    [InlineData("guidance", "guidance/ks4", true)]
    [InlineData("guidance", "guidance-old", false)]
    [InlineData("guidance/ks4", "guidance", false)]
    [InlineData("guidance", "GUIDANCE/ks4", true)]
    // A malformed prefix is not "no prefix": it covers nothing rather than the whole site.
    [InlineData("../etc", "guidance", false)]
    [InlineData("guidance?x=1", "guidance", false)]
    public void Covers(string prefix, string pagePath, bool expected) =>
        Assert.Equal(expected, NotificationRuleScope.Covers(prefix, pagePath));
}
