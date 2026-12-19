using System.Globalization;

namespace DfE.CheckPerformanceData.Web.Extensions;

/// <summary>
/// Presentation helper for admin and operations pages, which show stored UTC instants as they are
/// (see the Time rules in AGENTS.md). School-facing pages use <see cref="LondonTime"/> instead.
/// </summary>
public static class UtcTime
{
    /// <summary>Formats an instant as UTC with the invariant culture, for example "24 Jun 2026 13:05 UTC".</summary>
    public static string ToUtcString(this DateTime instant, string format = LondonTime.Friendly)
    {
        var utc = instant.Kind switch
        {
            DateTimeKind.Utc => instant,
            DateTimeKind.Unspecified => DateTime.SpecifyKind(instant, DateTimeKind.Utc),
            _ => instant.ToUniversalTime(),
        };

        return utc.ToString(format, CultureInfo.InvariantCulture) + " UTC";
    }

    /// <summary>Nullable overload; returns an empty string when there is no value.</summary>
    public static string ToUtcString(this DateTime? instant, string format = LondonTime.Friendly) =>
        instant is { } d ? d.ToUtcString(format) : string.Empty;
}
