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

    // A send whose every change went into summary emails has nothing sent yet, but it has started:
    // its changes are waiting for a summary.
    [Fact]
    public void DeliveryText_IsNotNotStarted_WhenEveryRowIsHeldForASummary()
    {
        var counts = new NotificationSendCounts(0, 0, 0, 0, 0, 0, new DeliveryBreakdown(0, 0, 0), Held: 3, HeldWaiting: 3);

        Assert.Equal("0 delivered · 0 failed · 0 unknown · 3 in a summary email",
            NotificationSendDisplay.DeliveryText(counts));
    }

    [Fact]
    public void DeliveryText_IsNotNotStarted_WhenEveryRowWasSkipped()
    {
        var counts = new NotificationSendCounts(0, 0, 0, 0, 2, 0, new DeliveryBreakdown(0, 0, 0));

        Assert.Equal("0 delivered · 0 failed · 0 unknown · 2 not sent", NotificationSendDisplay.DeliveryText(counts));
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

    [Theory]
    [InlineData(NotificationSendKinds.DailyDigest, false, true, NotificationSendTopic.Summary)]
    [InlineData(NotificationSendKinds.WeeklyDigest, true, true, NotificationSendTopic.Summary)]
    [InlineData(NotificationSendKinds.ListWelcome, true, true, NotificationSendTopic.MailingList)]
    [InlineData(NotificationSendKinds.PageChanged, true, true, NotificationSendTopic.DeletedPage)]
    [InlineData(NotificationSendKinds.PageChanged, false, false, NotificationSendTopic.MissingPage)]
    [InlineData(NotificationSendKinds.PageChanged, false, true, NotificationSendTopic.Page)]
    public void Topic_ChecksTheKindFirst_ThenWhetherThePageIsThere(
        string kind, bool pageDeleted, bool hasTitle, NotificationSendTopic expected)
    {
        var send = Summary(null) with
        {
            Kind = kind, PageDeleted = pageDeleted, PageNodeId = Guid.NewGuid(), PageTitle = hasTitle ? "Results" : null
        };

        Assert.Equal(expected, NotificationSendDisplay.Topic(send));
    }

    [Fact]
    public void Topic_APageSendWithNoPageId_IsAMissingPage() =>
        Assert.Equal(NotificationSendTopic.MissingPage,
            NotificationSendDisplay.Topic(Summary(null) with { PageNodeId = null, PageTitle = "Results" }));

    [Fact]
    public void MailingListText_NamesTheList_OrSaysItIsGone()
    {
        Assert.Equal("Heads", NotificationSendDisplay.MailingListText(Summary(null) with { MailingListName = "Heads" }));
        Assert.Equal("Mailing list no longer exists", NotificationSendDisplay.MailingListText(Summary(null)));
    }

    [Fact]
    public void KindAndTemplate_AddsTheTemplateOnlyWhenTheSendNamesOne()
    {
        Assert.Equal("Page changed", NotificationSendDisplay.KindAndTemplate(Summary(null)));
        Assert.Equal("Page changed · Page update version 3", NotificationSendDisplay.KindAndTemplate(
            Summary(null) with { TemplateName = "Page update", TemplateVersion = 3 }));
    }
}
