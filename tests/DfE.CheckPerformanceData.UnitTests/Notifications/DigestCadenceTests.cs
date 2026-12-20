using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class DigestCadenceTests
{
    [Theory]
    [InlineData(DigestCadence.Immediate, DigestCadence.Immediate, DigestCadence.Immediate)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Daily, DigestCadence.Daily)]
    [InlineData(DigestCadence.Daily, DigestCadence.Immediate, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Weekly, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Daily, DigestCadence.Weekly, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Weekly, DigestCadence.Daily, DigestCadence.Weekly)]
    public void LessFrequent_PicksTheChoiceWithFewerEmails(string first, string second, string expected) =>
        Assert.Equal(expected, DigestCadence.LessFrequent(first, second));

    [Theory]
    [InlineData("weekly", DigestCadence.Daily, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, "Monthly", DigestCadence.Immediate)]
    [InlineData("Monthly", DigestCadence.Immediate, DigestCadence.Immediate)]
    public void LessFrequent_AnUnknownValueNeverWins(string first, string second, string expected) =>
        Assert.Equal(expected, DigestCadence.LessFrequent(first, second));
}
