using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationSendDisplayTests
{
    [Fact]
    public void DeliveryText_IsNotStarted_WhenNothingHasBeenTried()
    {
        var counts = new NotificationSendCounts(0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0));

        Assert.Equal("Not started", NotificationSendDisplay.DeliveryText(counts));
    }

    [Fact]
    public void DeliveryText_ListsTheParts_AndAddsWaitingAndNotSentOnlyWhenPresent()
    {
        var counts = new NotificationSendCounts(2, 1, 5, 0, 4, 0, new DeliveryBreakdown(3, 1, 1));

        Assert.Equal("3 delivered · 1 failed · 1 unknown · 3 waiting · 4 not sent",
            NotificationSendDisplay.DeliveryText(counts));
    }

    [Theory]
    [InlineData("PageChanged", "Page changed")]
    [InlineData("ListWelcome", "List welcome")]
    [InlineData("DailyDigest", "Daily summary")]
    [InlineData("WeeklyDigest", "Weekly summary")]
    [InlineData("Other", "Other")]
    public void KindLabel_NamesEveryKind(string kind, string expected) =>
        Assert.Equal(expected, NotificationSendDisplay.KindLabel(kind));

    [Fact]
    public void DeliveryText_AddsTheHeldCount_AndDoesNotCallItNotSent()
    {
        var counts = new NotificationSendCounts(0, 0, 5, 0, 0, 0, new DeliveryBreakdown(3, 1, 1), Held: 4);

        Assert.Equal("3 delivered · 1 failed · 1 unknown · 4 in a summary email",
            NotificationSendDisplay.DeliveryText(counts));
    }

    private static NotificationSendSummary Summary(DateTime? recipientsPurgedAtUtc) => new()
    {
        Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "Page updated", Kind = "PageChanged",
        RecipientCount = 12, Counts = new NotificationSendCounts(0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0)),
        RecipientsPurgedAtUtc = recipientsPurgedAtUtc
    };

    // After the retention purge, the counts read zero. The list says the details went instead of
    // "Not started".
    [Fact]
    public void DeliveryText_ForASendWhoseRecipientDetailsWereDeleted_SaysSo()
    {
        Assert.Equal("Recipient details deleted",
            NotificationSendDisplay.DeliveryText(Summary(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))));
    }

    [Fact]
    public void DeliveryText_ForASendWithItsRecipientDetails_UsesTheCounts()
    {
        Assert.Equal("Not started", NotificationSendDisplay.DeliveryText(Summary(null)));
    }
}
