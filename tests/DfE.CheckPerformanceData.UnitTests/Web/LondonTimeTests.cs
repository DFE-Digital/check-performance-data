using DfE.CheckPerformanceData.Web.Extensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class LondonTimeTests
{
    [Fact]
    public void ToLondon_AddsOneHour_ForUtcInstantDuringBst()
    {
        // 24 June is British Summer Time (UTC+1).
        var utc = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc);

        var london = LondonTime.ToLondon(utc);

        Assert.Equal(new DateTime(2026, 6, 24, 13, 0, 0), london);
    }

    [Fact]
    public void ToLondon_KeepsSameTime_ForUtcInstantDuringGmt()
    {
        // 15 January is Greenwich Mean Time (UTC+0).
        var utc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);

        var london = LondonTime.ToLondon(utc);

        Assert.Equal(new DateTime(2026, 1, 15, 12, 0, 0), london);
    }

    [Fact]
    public void ToLondon_TreatsUnspecifiedKindAsUtc()
    {
        var unspecified = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Unspecified);
        var utc = DateTime.SpecifyKind(unspecified, DateTimeKind.Utc);

        Assert.Equal(LondonTime.ToLondon(utc), LondonTime.ToLondon(unspecified));
    }

    [Fact]
    public void ToLondon_ConvertsLocalKind_ViaUtc()
    {
        var utc = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc);
        var local = utc.ToLocalTime(); // Kind = Local

        Assert.Equal(LondonTime.ToLondon(utc), LondonTime.ToLondon(local));
    }

    [Fact]
    public void ToLondonString_FormatsConvertedValue()
    {
        var utc = new DateTime(2026, 6, 24, 12, 5, 0, DateTimeKind.Utc);

        Assert.Equal("24 Jun 2026 13:05", utc.ToLondonString(LondonTime.Friendly));
    }

    [Fact]
    public void ToLondonString_ReturnsEmpty_ForNull()
    {
        DateTime? value = null;

        Assert.Equal(string.Empty, value.ToLondonString(LondonTime.Friendly));
    }

    [Fact]
    public void LondonToUtc_SubtractsOneHour_ForBstWallClock()
    {
        var wallClock = new DateTime(2026, 6, 24, 13, 0, 0, DateTimeKind.Unspecified);

        var utc = LondonTime.LondonToUtc(wallClock);

        Assert.Equal(new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void LondonToUtc_RoundTripsWithToLondon()
    {
        var wallClock = new DateTime(2026, 6, 24, 13, 0, 0, DateTimeKind.Unspecified);

        var roundTripped = LondonTime.ToLondon(LondonTime.LondonToUtc(wallClock));

        Assert.Equal(wallClock, roundTripped);
    }

    // ── TryLondonToUtc ──────────────────────────────────────────────────────
    //
    // Every date below is found relative to "today" rather than written as a literal, so these
    // tests keep passing however far into the future the suite is run.

    [Fact]
    public void TryLondonToUtc_InSummer_SubtractsAnHour()
    {
        var bstDate = NextDateWhere(d => LondonTime.Zone.IsDaylightSavingTime(d.AddHours(13)));
        var wallClock = bstDate.AddHours(13);

        var ok = LondonTime.TryLondonToUtc(wallClock, out var utc);

        Assert.True(ok);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(wallClock.AddHours(-1), DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    [Fact]
    public void TryLondonToUtc_InWinter_IsUnchanged()
    {
        var gmtDate = NextDateWhere(d => !LondonTime.Zone.IsDaylightSavingTime(d.AddHours(13)));
        var wallClock = gmtDate.AddHours(13);

        var ok = LondonTime.TryLondonToUtc(wallClock, out var utc);

        Assert.True(ok);
        Assert.Equal(wallClock, DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    [Fact]
    public void TryLondonToUtc_InTheSpringForwardGap_ReturnsFalse()
    {
        var gapMoment = NextInvalidMoment();

        var ok = LondonTime.TryLondonToUtc(gapMoment, out _);

        Assert.False(ok);
    }

    [Fact]
    public void TryLondonToUtc_InTheAutumnRepeat_PicksTheFirstOccurrence()
    {
        var ambiguousMoment = NextAmbiguousMoment();

        var ok = LondonTime.TryLondonToUtc(ambiguousMoment, out var utc);

        Assert.True(ok);
        // The first occurrence is BST — the larger (summer) UTC offset, so the earlier instant.
        var offsets = LondonTime.Zone.GetAmbiguousTimeOffsets(
            DateTime.SpecifyKind(ambiguousMoment, DateTimeKind.Unspecified));
        var expected = DateTime.SpecifyKind(ambiguousMoment, DateTimeKind.Unspecified) - offsets.Max();
        Assert.Equal(expected, DateTime.SpecifyKind(utc, DateTimeKind.Unspecified));
    }

    // Looks forward day by day (bounded, so a broken zone database fails fast rather than looping
    // forever) for a date matching the given predicate at 13:00 local time.
    private static DateTime NextDateWhere(Func<DateTime, bool> predicateAt13) =>
        Enumerable.Range(0, 400)
            .Select(offset => DateTime.UtcNow.Date.AddDays(offset))
            .First(predicateAt13);

    // The clocks go forward at 01:00 UK time on the last Sunday in March, so 01:30 that day never
    // exists. Scanning for IsInvalidTime finds it without hard-coding which Sunday it falls on.
    private static DateTime NextInvalidMoment() =>
        Enumerable.Range(0, 400)
            .Select(offset => DateTime.UtcNow.Date.AddDays(offset).AddHours(1).AddMinutes(30))
            .First(d => LondonTime.Zone.IsInvalidTime(DateTime.SpecifyKind(d, DateTimeKind.Unspecified)));

    // The clocks go back at 02:00 UK time on the last Sunday in October, repeating 01:00-01:59.
    private static DateTime NextAmbiguousMoment() =>
        Enumerable.Range(0, 400)
            .Select(offset => DateTime.UtcNow.Date.AddDays(offset).AddHours(1).AddMinutes(30))
            .First(d => LondonTime.Zone.IsAmbiguousTime(DateTime.SpecifyKind(d, DateTimeKind.Unspecified)));
}
