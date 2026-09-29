using System.Globalization;
using DfE.CheckPerformanceData.Web.Extensions;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

/// <summary>Bound fields from the schedule form. <see cref="StartOption"/> is <c>"now"</c> or
/// <c>"at"</c>; <see cref="StartAt"/> and <see cref="EndAt"/> are the raw, unparsed text a browser
/// posted from a <c>datetime-local</c> input (or a text fallback).</summary>
public sealed record EmailTemplateScheduleForm
{
    public string? StartOption { get; init; }
    public string? StartAt { get; init; }
    public string? EndAt { get; init; }
    public bool CancelSchedule { get; init; }

    // What a native datetime-local control posts.
    private const string DateTimeLocalFormat = "yyyy-MM-ddTHH:mm";

    // What a datetime-local control posts when its step attribute allows seconds — not set on this
    // form's inputs, but accepted rather than refused if a browser or a crafted POST sends it.
    private const string DateTimeLocalWithSecondsFormat = "yyyy-MM-ddTHH:mm:ss";

    // What someone types into the text fallback a browser with no datetime-local support shows.
    private const string TypedFormat = "d/M/yyyy H:mm";

    /// <summary>Parses a UK wall-clock value in either format and converts it to UTC. False (with a
    /// message) for unparseable text or a UK time that does not exist (the spring-forward gap).</summary>
    public static bool TryParseLondon(string? input, out DateTime utc, out string? error)
    {
        utc = default;

        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = "Enter a date and time, for example 25/12/2026 09:00";
            return false;
        }

        if (!DateTime.TryParseExact(
                trimmed, [DateTimeLocalFormat, DateTimeLocalWithSecondsFormat, TypedFormat],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var wallClock))
        {
            error = "Enter a date and time, for example 25/12/2026 09:00";
            return false;
        }

        if (!LondonTime.TryLondonToUtc(wallClock, out utc))
        {
            error = "Enter a time that exists in UK time. The clocks go forward that night, so times " +
                    "from 1am to 1:59am do not exist";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>The value to put back into a <c>datetime-local</c> input: the instant shown in UK
    /// time, in the format the control itself posts. Empty when there is no value.</summary>
    public static string DateTimeLocalValue(DateTime? utc) =>
        utc is { } d ? LondonTime.ToLondon(d).ToString(DateTimeLocalFormat, CultureInfo.InvariantCulture) : string.Empty;
}
