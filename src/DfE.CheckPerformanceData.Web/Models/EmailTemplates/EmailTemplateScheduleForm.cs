using System.Globalization;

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

    /// <summary>The version's minor version when the page was opened, posted back so a save made in
    /// between is refused rather than silently scheduled.</summary>
    public int? MinorVersion { get; init; }

    // What a native datetime-local control posts.
    private const string DateTimeLocalFormat = "yyyy-MM-ddTHH:mm";

    // What a datetime-local control posts when its step attribute allows seconds — not set on this
    // form's inputs, but accepted rather than refused if a browser or a crafted POST sends it.
    private const string DateTimeLocalWithSecondsFormat = "yyyy-MM-ddTHH:mm:ss";

    // What someone types into the text fallback a browser with no datetime-local support shows.
    private const string TypedFormat = "d/M/yyyy H:mm";

    /// <summary>Parses a UTC value in either format. The schedule page is an admin page, so it takes
    /// and shows UTC. False (with a message) for empty or unparseable text.</summary>
    public static bool TryParseUtc(string? input, out DateTime utc, out string? error)
    {
        utc = default;

        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || !DateTime.TryParseExact(
                trimmed, [DateTimeLocalFormat, DateTimeLocalWithSecondsFormat, TypedFormat],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            error = "Enter a date and time in UTC, for example 25/12/2026 09:00";
            return false;
        }

        utc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        error = null;
        return true;
    }

    /// <summary>The value to put back into a <c>datetime-local</c> input: the instant in UTC, in the
    /// format the control itself posts. Empty when there is no value.</summary>
    public static string DateTimeLocalValue(DateTime? utc) =>
        utc is { } d ? d.ToString(DateTimeLocalFormat, CultureInfo.InvariantCulture) : string.Empty;
}
