using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Models;

public sealed class TemplateTestSendMessagesTests
{
    [Fact]
    public void For_RateLimited_UserHour_NamesTheLimitAndTheResetTime()
    {
        var result = new TemplateTestSendResult
        {
            Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.UserHour, LimitValue = 20,
            ResetsAtUtc = DateTime.UtcNow.AddMinutes(45)
        };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.NotNull(message);
        Assert.Contains("20 test emails", message!.Message, StringComparison.Ordinal);
        Assert.Contains("hour", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_RateLimited_UserDay_DescribesAFixedTwentyFourHourWindow_NotACalendarDay()
    {
        // The window opens at the first send in the last 24 hours, not at midnight, so "today" is
        // wrong whenever the reset time lands on the following calendar day.
        var result = new TemplateTestSendResult
        {
            Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.UserDay, LimitValue = 60,
            ResetsAtUtc = DateTime.UtcNow.AddHours(20)
        };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("60 test emails", message!.Message, StringComparison.Ordinal);
        Assert.Contains("in the last 24 hours", message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("today", message.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_RateLimited_Address_NamesTheAddressLimit()
    {
        var result = new TemplateTestSendResult
        {
            Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.Address, LimitValue = 5,
            ResetsAtUtc = DateTime.UtcNow.AddHours(20)
        };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("This address", message!.Message, StringComparison.Ordinal);
        Assert.Contains("5 test emails", message.Message, StringComparison.Ordinal);
        Assert.Contains("24 hours", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_RateLimited_Environment_NamesEveryAdministrator()
    {
        var result = new TemplateTestSendResult
        {
            Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.Environment, LimitValue = 200,
            ResetsAtUtc = DateTime.UtcNow.AddHours(10)
        };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("This environment", message!.Message, StringComparison.Ordinal);
        Assert.Contains("200 test emails", message.Message, StringComparison.Ordinal);
        Assert.Contains("all administrators", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_NotOnGuestList_MentionsTrialMode()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.NotOnGuestList };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("trial mode", message!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_Suppressed_SaysTheAddressIsBlocked_AndNothingWasSent()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.Suppressed };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Equal("field", message!.Field);
        Assert.Contains("blocked", message.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bounced", message.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was sent", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_SendFailed_SaysTryAgainLater()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.SendFailed };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("try again later", message!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_LinkRejected_MentionsTheLinkAddressSetting()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.LinkRejected };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("link address setting", message!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_InvalidAddress_ShowsTheGdsFormatHint()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.InvalidAddress };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("name@example.com", message!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_NoOwnAddress_SaysTheAccountHasNoAddress()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.NoOwnAddress };

        var message = TemplateTestSendMessages.For(result, "field");

        Assert.Contains("no email address", message!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_Sent_ReturnsNull()
    {
        var result = new TemplateTestSendResult { Status = TemplateTestSendStatus.Sent };

        Assert.Null(TemplateTestSendMessages.For(result, "field"));
    }

    [Fact]
    public void For_RateLimited_SameLondonDay_ShowsTimeOnly()
    {
        // Just after London midnight in winter: the refusal and the reset are both on 14 December.
        var message = RateLimitedMessage(
            refusedAtUtc: new DateTime(2026, 12, 14, 0, 2, 0, DateTimeKind.Utc),
            resetsAtUtc: new DateTime(2026, 12, 14, 0, 7, 0, DateTimeKind.Utc));

        Assert.EndsWith("after 12:07am.", message, StringComparison.Ordinal);
        Assert.DoesNotContain("2026", message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_RateLimited_ResetOnTheNextLondonDay_ShowsTheDate()
    {
        var message = RateLimitedMessage(
            refusedAtUtc: new DateTime(2026, 12, 13, 23, 58, 0, DateTimeKind.Utc),
            resetsAtUtc: new DateTime(2026, 12, 14, 0, 3, 0, DateTimeKind.Utc));

        Assert.EndsWith("after 12:03am on 14 December 2026.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_RateLimited_ComparesLondonDaysNotUtcDays()
    {
        // Summer time: both instants are on 1 July in UTC, but the reset is on 2 July in London.
        var message = RateLimitedMessage(
            refusedAtUtc: new DateTime(2026, 7, 1, 22, 58, 0, DateTimeKind.Utc),
            resetsAtUtc: new DateTime(2026, 7, 1, 23, 3, 0, DateTimeKind.Utc));

        Assert.EndsWith("after 12:03am on 2 July 2026.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void For_RateLimited_WithoutARefusalTime_ShowsTheDate()
    {
        // A reset at this very moment would be "today" by the clock; with no refusal time the
        // message must still give the date rather than guess from the clock.
        var resetsAtUtc = DateTime.UtcNow;

        var message = RateLimitedMessage(refusedAtUtc: null, resetsAtUtc: resetsAtUtc);

        Assert.Contains(" on ", message, StringComparison.Ordinal);
    }

    private static string RateLimitedMessage(DateTime? refusedAtUtc, DateTime resetsAtUtc)
    {
        var result = new TemplateTestSendResult
        {
            Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.UserHour, LimitValue = 20,
            ResetsAtUtc = resetsAtUtc, RefusedAtUtc = refusedAtUtc
        };

        return TemplateTestSendMessages.For(result, "field")!.Message;
    }
}
