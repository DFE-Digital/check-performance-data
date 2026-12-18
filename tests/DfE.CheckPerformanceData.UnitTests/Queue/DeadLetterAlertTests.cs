using DfE.CheckPerformanceData.Application.Queue;

namespace DfE.CheckPerformanceData.Application.UnitTests.Queue;

public sealed class DeadLetterAlertTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" , ,")]
    public void ParseRecipients_WithNoAddress_ReturnsNone(string csv) =>
        Assert.Empty(DeadLetterAlert.ParseRecipients(csv));

    [Fact]
    public void ParseRecipients_TrimsAndRemovesRepeats() =>
        Assert.Equal(
            ["ops@example.com", "owner@example.com"],
            DeadLetterAlert.ParseRecipients(" ops@example.com, owner@example.com ,OPS@example.com"));

    [Theory]
    [InlineData(int.MinValue, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(24, 24)]
    [InlineData(720, 720)]
    [InlineData(int.MaxValue, 720)]
    public void ResolveInterval_LimitsTheSetting(int configured, int expectedHours) =>
        Assert.Equal(TimeSpan.FromHours(expectedHours), DeadLetterAlert.ResolveInterval(configured));
}
