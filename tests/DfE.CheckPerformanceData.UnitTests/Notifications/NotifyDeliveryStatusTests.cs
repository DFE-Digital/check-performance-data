using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotifyDeliveryStatusTests
{
    [Theory]
    [InlineData(NotifyDeliveryStatus.Delivered)]
    [InlineData(NotifyDeliveryStatus.PermanentFailure)]
    [InlineData(NotifyDeliveryStatus.TemporaryFailure)]
    [InlineData(NotifyDeliveryStatus.TechnicalFailure)]
    public void IsTerminalFromNotify_TrueForEveryTerminalValue(string status)
    {
        Assert.True(NotifyDeliveryStatus.IsTerminalFromNotify(status));
    }

    [Theory]
    [InlineData("created")]
    [InlineData("sending")]
    [InlineData("pending")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(NotifyDeliveryStatus.UnknownAfterRetention)]
    [InlineData("Delivered")]
    public void IsTerminalFromNotify_FalseForEverythingElse(string? status)
    {
        Assert.False(NotifyDeliveryStatus.IsTerminalFromNotify(status));
    }
}
