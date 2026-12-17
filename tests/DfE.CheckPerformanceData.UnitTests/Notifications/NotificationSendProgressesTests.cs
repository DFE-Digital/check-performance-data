using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationSendProgressesTests
{
    [Theory]
    [InlineData(true, 3, 0, 7, NotificationSendProgress.Stopped)]   // stopped, still waiting rows
    [InlineData(true, 0, 0, 10, NotificationSendProgress.Stopped)]  // stopped, nothing left
    [InlineData(false, 0, 0, 10, NotificationSendProgress.Finished)] // nothing waiting or in flight
    [InlineData(false, 10, 0, 0, NotificationSendProgress.Queued)]  // all waiting, nothing processed
    [InlineData(false, 0, 4, 0, NotificationSendProgress.Sending)]  // in flight only
    [InlineData(false, 3, 2, 5, NotificationSendProgress.Sending)]  // some processed, some waiting
    public void Derive_ReadsTheCountsCorrectly(
        bool cancelled, int waiting, int inFlight, int processed, NotificationSendProgress expected)
    {
        var cancelledAtUtc = cancelled ? DateTime.UtcNow : (DateTime?)null;

        Assert.Equal(expected, NotificationSendProgresses.Derive(cancelledAtUtc, waiting, inFlight, processed));
    }

    [Theory]
    [InlineData(false, 5, 0, true)]
    [InlineData(false, 0, 2, true)]
    [InlineData(false, 0, 0, false)]
    [InlineData(true, 5, 0, false)]
    [InlineData(true, 0, 2, false)]
    public void CanBeStopped_OnlyWhileSomethingIsWaitingOrInFlight_AndNotAlreadyStopped(
        bool cancelled, int waiting, int inFlight, bool expected)
    {
        var cancelledAtUtc = cancelled ? DateTime.UtcNow : (DateTime?)null;

        Assert.Equal(expected, NotificationSendProgresses.CanBeStopped(cancelledAtUtc, waiting, inFlight));
    }

    [Theory]
    [InlineData(0, 0, 0, 3, NotificationSendProgress.Queued)]   // every follower held, none gathered
    [InlineData(0, 0, 4, 3, NotificationSendProgress.Sending)]  // the others are sent, held still wait
    [InlineData(0, 0, 4, 0, NotificationSendProgress.Finished)] // every held change is gathered
    public void Derive_CountsHeldChangesThatWaitForASummary(
        int waiting, int inFlight, int processed, int heldWaiting, NotificationSendProgress expected)
    {
        Assert.Equal(expected, NotificationSendProgresses.Derive(null, waiting, inFlight, processed, heldWaiting));
    }

    [Theory]
    [InlineData(false, 3, true)]
    [InlineData(true, 3, false)]
    [InlineData(false, 0, false)]
    public void CanBeStopped_WhileAHeldChangeWaitsForASummary(bool cancelled, int heldWaiting, bool expected)
    {
        var cancelledAtUtc = cancelled ? DateTime.UtcNow : (DateTime?)null;

        Assert.Equal(expected, NotificationSendProgresses.CanBeStopped(cancelledAtUtc, 0, 0, heldWaiting));
    }

    [Fact]
    public void EveryProgress_HasALabelAndATag()
    {
        foreach (var progress in Enum.GetValues<NotificationSendProgress>())
        {
            var label = NotificationSendDisplay.ProgressLabel(progress);
            var tag = NotificationSendDisplay.ProgressTag(progress);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.False(string.IsNullOrWhiteSpace(tag));
        }

        Assert.Equal("Queued", NotificationSendDisplay.ProgressLabel(NotificationSendProgress.Queued));
        Assert.Equal("Sending", NotificationSendDisplay.ProgressLabel(NotificationSendProgress.Sending));
        Assert.Equal("Finished", NotificationSendDisplay.ProgressLabel(NotificationSendProgress.Finished));
        Assert.Equal("Stopped", NotificationSendDisplay.ProgressLabel(NotificationSendProgress.Stopped));
    }
}
