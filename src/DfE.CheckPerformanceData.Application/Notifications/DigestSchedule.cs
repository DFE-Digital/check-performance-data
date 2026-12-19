using DfE.CheckPerformanceData.Application.Common;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Works out when a summary email is due. The hour and the weekday are Europe/London wall-clock
/// values. The functions are pure: the caller passes the current instant.
/// </summary>
public static class DigestSchedule
{
    public const int DefaultHour = 8;

    /// <summary>1 is Monday and 7 is Sunday.</summary>
    public const int DefaultWeekday = 1;

    private static readonly TimeZoneInfo London = UkTimeProvider.Zone;

    public static bool IsHourValid(int hour) => hour is >= 0 and <= 23;

    public static bool IsWeekdayValid(int weekday) => weekday is >= 1 and <= 7;

    /// <summary>The hour, or <see cref="DefaultHour"/> when it is out of range.</summary>
    public static int HourOrDefault(int hour) => IsHourValid(hour) ? hour : DefaultHour;

    /// <summary>The weekday, or <see cref="DefaultWeekday"/> when it is out of range.</summary>
    public static int WeekdayOrDefault(int weekday) => IsWeekdayValid(weekday) ? weekday : DefaultWeekday;

    /// <summary>
    /// The most recent due instant at or before <paramref name="nowUtc"/>. A value out of range
    /// uses its default. A London hour that does not exist moves one hour later. A London hour
    /// that happens twice uses the first.
    /// </summary>
    public static DateTimeOffset MostRecentDue(string cadence, int hour, int weekday, DateTimeOffset nowUtc)
    {
        var h = HourOrDefault(hour);
        var w = WeekdayOrDefault(weekday);
        var weekly = cadence == DigestCadence.Weekly;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, London).DateTime);
        var date = today;
        if (weekly)
        {
            var todayIso = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
            date = today.AddDays(-((todayIso - w + 7) % 7));
        }

        var step = weekly ? 7 : 1;
        var due = DueOn(date, h);
        while (due > nowUtc)
        {
            date = date.AddDays(-step);
            due = DueOn(date, h);
        }

        return due;
    }

    /// <summary>The London date of the due instant. It names the period a run belongs to.</summary>
    public static DateOnly PeriodDate(DateTimeOffset dueUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(dueUtc, London).DateTime);

    private static DateTimeOffset DueOn(DateOnly date, int hour)
    {
        var local = date.ToDateTime(new TimeOnly(hour, 0), DateTimeKind.Unspecified);
        if (London.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        var offset = London.IsAmbiguousTime(local)
            ? London.GetAmbiguousTimeOffsets(local).Max()
            : London.GetUtcOffset(local);

        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
