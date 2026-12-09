using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Models;

public sealed class EmailTemplateScheduleFormTests
{
    [Fact]
    public void ParsesTheDateTimeLocalFormat()
    {
        var future = NextGmtDate();
        var input = $"{future:yyyy-MM-dd}T09:00";

        var ok = EmailTemplateScheduleForm.TryParseLondon(input, out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(future.Year, future.Month, future.Day, 9, 0, 0, DateTimeKind.Unspecified),
            DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    [Fact]
    public void ParsesATypedDayMonthYearTime()
    {
        var future = NextGmtDate();
        var input = $"{future.Day}/{future.Month}/{future.Year} 09:00";

        var ok = EmailTemplateScheduleForm.TryParseLondon(input, out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(future.Year, future.Month, future.Day, 9, 0, 0, DateTimeKind.Unspecified),
            DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    [Fact]
    public void ParsesTheDateTimeLocalFormat_WithSeconds()
    {
        // A datetime-local input only posts seconds when its step attribute allows them (this form's
        // inputs don't set one), but a value that includes them must still be accepted rather than
        // refused with "Enter a date and time".
        var future = NextGmtDate();
        var input = $"{future:yyyy-MM-dd}T09:00:30";

        var ok = EmailTemplateScheduleForm.TryParseLondon(input, out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(future.Year, future.Month, future.Day, 9, 0, 30, DateTimeKind.Unspecified),
            DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    [Fact]
    public void ParsesABritishSummerTimeValue_AsOneHourBeforeInUtc()
    {
        var ok = EmailTemplateScheduleForm.TryParseLondon("2026-07-01T13:00", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void ParsesATimeInTheRepeatedAutumnHour_AsItsFirstOccurrence()
    {
        // The clocks go back at 02:00 BST on 25 October 2026, so 01:30 happens twice. The first one is BST.
        var ok = EmailTemplateScheduleForm.TryParseLondon("2026-10-25T01:30", out var utc, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void RejectsText_WithTheExampleMessage()
    {
        var ok = EmailTemplateScheduleForm.TryParseLondon("not a date", out _, out var error);

        Assert.False(ok);
        Assert.Equal("Enter a date and time, for example 25/12/2026 09:00", error);
    }

    [Fact]
    public void ANonExistentUkTime_GetsTheClocksGoForwardMessage()
    {
        var gap = NextSpringForwardGap();
        var input = $"{gap:yyyy-MM-dd}T{gap:HH:mm}";

        var ok = EmailTemplateScheduleForm.TryParseLondon(input, out _, out var error);

        Assert.False(ok);
        Assert.Equal(
            "Enter a time that exists in UK time. The clocks go forward that night, so times from 1am to 1:59am do not exist",
            error);
    }

    [Fact]
    public void DateTimeLocalValue_ShowsUkTime()
    {
        var utc = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc); // BST: 13:00 local

        Assert.Equal("2026-06-24T13:00", EmailTemplateScheduleForm.DateTimeLocalValue(utc));
    }

    [Fact]
    public void DateTimeLocalValue_IsEmpty_ForNull()
    {
        Assert.Equal(string.Empty, EmailTemplateScheduleForm.DateTimeLocalValue(null));
    }

    private static DateTime NextGmtDate() =>
        Enumerable.Range(1, 400)
            .Select(offset => DateTime.UtcNow.Date.AddDays(offset))
            .First(d => !LondonTime.Zone.IsDaylightSavingTime(d.AddHours(9)));

    private static DateTime NextSpringForwardGap() =>
        Enumerable.Range(0, 400)
            .Select(offset => DateTime.UtcNow.Date.AddDays(offset).AddHours(1).AddMinutes(30))
            .First(d => LondonTime.Zone.IsInvalidTime(DateTime.SpecifyKind(d, DateTimeKind.Unspecified)));
}
