using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>A summary kind names the frequency it serves. Any other kind names none.</summary>
public sealed class NotificationSendKindsTests
{
    [Theory]
    [InlineData(NotificationSendKinds.DailyDigest, DigestCadence.Daily)]
    [InlineData(NotificationSendKinds.WeeklyDigest, DigestCadence.Weekly)]
    [InlineData(NotificationSendKinds.PageChanged, null)]
    [InlineData(NotificationSendKinds.ListWelcome, null)]
    [InlineData("dailydigest", null)]
    [InlineData("", null)]
    public void SummaryCadence_NamesTheFrequencyOfASummaryOnly(string kind, string? expected) =>
        Assert.Equal(expected, NotificationSendKinds.SummaryCadence(kind));
}
