using DfE.CheckPerformanceData.Web.Extensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class UtcTimeTests
{
    [Fact]
    public void ToUtcString_KeepsTheInstantAsUtc_DuringBst()
    {
        var utc = new DateTime(2026, 6, 24, 12, 5, 0, DateTimeKind.Utc);

        Assert.Equal("24 Jun 2026 12:05 UTC", utc.ToUtcString());
    }

    [Fact]
    public void ToUtcString_TreatsAnUnspecifiedKindAsUtc()
    {
        var unspecified = new DateTime(2026, 6, 24, 12, 5, 0, DateTimeKind.Unspecified);

        Assert.Equal("2026-06-24 12:05 UTC", unspecified.ToUtcString("yyyy-MM-dd HH:mm"));
    }

    [Fact]
    public void ToUtcString_ReturnsEmpty_ForNull()
    {
        DateTime? none = null;

        Assert.Equal(string.Empty, none.ToUtcString());
    }
}
