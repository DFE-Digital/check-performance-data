using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class DigestScheduleTests
{
    private static DateTimeOffset Utc(int y, int m, int d, int h, int min = 0) =>
        new(y, m, d, h, min, 0, TimeSpan.Zero);

    [Fact]
    public void Daily_BeforeTheHour_DueInstantIsYesterday()
    {
        // Wed 2026-01-14 07:30 London (GMT); due hour 08.
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 8, 1, Utc(2026, 1, 14, 7, 30));

        Assert.Equal(Utc(2026, 1, 13, 8), due);
    }

    [Fact]
    public void Daily_AtTheHour_DueInstantIsToday()
    {
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 8, 1, Utc(2026, 1, 14, 8));

        Assert.Equal(Utc(2026, 1, 14, 8), due);
    }

    [Fact]
    public void Daily_InBst_0800London_Is0700Utc()
    {
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 8, 1, Utc(2026, 7, 15, 12));

        Assert.Equal(Utc(2026, 7, 15, 7), due);
    }

    [Fact]
    public void Daily_InGmt_0800London_Is0800Utc()
    {
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 8, 1, Utc(2026, 12, 15, 12));

        Assert.Equal(Utc(2026, 12, 15, 8), due);
    }

    [Fact]
    public void Daily_SpringForwardDay_Hour1_MovesTo0200Bst()
    {
        // 2026-03-29: 01:00 London does not exist. It moves one hour later, 02:00 BST = 01:00 UTC.
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 1, 1, Utc(2026, 3, 29, 12));

        Assert.Equal(Utc(2026, 3, 29, 1), due);
    }

    [Fact]
    public void Daily_AutumnBackDay_Hour1_UsesTheFirstOccurrence()
    {
        // 2026-10-25: 01:00 London happens twice. The first is 01:00 BST = 00:00 UTC.
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 1, 1, Utc(2026, 10, 25, 12));

        Assert.Equal(Utc(2026, 10, 25, 0), due);
    }

    [Fact]
    public void Weekly_Monday0800_OnTuesday_DueInstantIsYesterday()
    {
        // Tue 2026-01-13.
        var due = DigestSchedule.MostRecentDue(DigestCadence.Weekly, 8, 1, Utc(2026, 1, 13, 10));

        Assert.Equal(Utc(2026, 1, 12, 8), due);
    }

    [Fact]
    public void Weekly_OnMondayBefore0800_DueInstantIsLastWeek()
    {
        var due = DigestSchedule.MostRecentDue(DigestCadence.Weekly, 8, 1, Utc(2026, 1, 12, 7));

        Assert.Equal(Utc(2026, 1, 5, 8), due);
    }

    [Fact]
    public void PeriodDate_IsTheLondonDateOfTheDueInstant()
    {
        // 00:30 UTC on 2026-07-15 is 01:30 London; due 08:00 London on the 14th is 07:00 UTC.
        var due = DigestSchedule.MostRecentDue(DigestCadence.Daily, 8, 1, Utc(2026, 7, 15, 0, 30));

        Assert.Equal(new DateOnly(2026, 7, 14), DigestSchedule.PeriodDate(due));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    public void HourOutOfRange_UsesTheDefault(int hour)
    {
        var now = Utc(2026, 1, 14, 12);

        Assert.Equal(
            DigestSchedule.MostRecentDue(DigestCadence.Daily, DigestSchedule.DefaultHour, 1, now),
            DigestSchedule.MostRecentDue(DigestCadence.Daily, hour, 1, now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void WeekdayOutOfRange_UsesTheDefault(int weekday)
    {
        var now = Utc(2026, 1, 14, 12);

        Assert.Equal(
            DigestSchedule.MostRecentDue(DigestCadence.Weekly, 8, DigestSchedule.DefaultWeekday, now),
            DigestSchedule.MostRecentDue(DigestCadence.Weekly, 8, weekday, now));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(24, true)]
    [InlineData(0, false)]
    [InlineData(23, false)]
    public void IsHourValid_Matches(int hour, bool outOfRange) =>
        Assert.Equal(!outOfRange, DigestSchedule.IsHourValid(hour));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public void IsWeekdayValid_Matches(int weekday, bool valid) =>
        Assert.Equal(valid, DigestSchedule.IsWeekdayValid(weekday));
}
