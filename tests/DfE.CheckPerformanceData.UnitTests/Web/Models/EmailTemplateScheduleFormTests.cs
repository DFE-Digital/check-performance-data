using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Models;

// The schedule page is an admin page, so it takes and shows UTC.
public sealed class EmailTemplateScheduleFormTests
{
    [Fact]
    public void ParsesTheDateTimeLocalFormat_AsUtc()
    {
        var ok = EmailTemplateScheduleForm.TryParseUtc("2026-07-01T09:00", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 7, 1, 9, 0, 0, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
    }

    [Fact]
    public void ParsesATypedDayMonthYearTime_AsUtc()
    {
        var ok = EmailTemplateScheduleForm.TryParseUtc("1/7/2026 09:00", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 7, 1, 9, 0, 0, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void ParsesTheDateTimeLocalFormat_WithSeconds()
    {
        // A datetime-local input only posts seconds when its step attribute allows them (this form's
        // inputs don't set one), but a value that includes them must still be accepted rather than
        // refused with "Enter a date and time".
        var ok = EmailTemplateScheduleForm.TryParseUtc("2026-07-01T09:00:30", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 7, 1, 9, 0, 30, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void ATimeInTheUkSpringForwardGap_IsAnOrdinaryUtcTime()
    {
        // 01:30 on 29 March 2026 does not exist in UK time, but it is a real UTC instant.
        var ok = EmailTemplateScheduleForm.TryParseUtc("2026-03-29T01:30", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 3, 29, 1, 30, 0, DateTimeKind.Utc), utc);
    }

    [Theory]
    [InlineData("not a date")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("2031-02-30T09:00")]
    public void RejectsAnythingElse_WithTheExampleMessage(string? input)
    {
        var ok = EmailTemplateScheduleForm.TryParseUtc(input, out _, out var error);

        Assert.False(ok);
        Assert.Equal("Enter a date and time in UTC, for example 25/12/2026 09:00", error);
    }

    [Fact]
    public void DateTimeLocalValue_ShowsUtc()
    {
        var utc = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal("2026-06-24T12:00", EmailTemplateScheduleForm.DateTimeLocalValue(utc));
    }

    [Fact]
    public void DateTimeLocalValue_IsEmpty_ForNull()
    {
        Assert.Equal(string.Empty, EmailTemplateScheduleForm.DateTimeLocalValue(null));
    }
}
