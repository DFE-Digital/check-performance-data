using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The London send time of each summary email, in words, for the preference hint.</summary>
public sealed record DigestSendTimeText(string Daily, string Weekly)
{
    private const int DefaultHour = 8;
    private const int DefaultWeekday = 1;

    private static readonly string[] Days =
        ["Mondays", "Tuesdays", "Wednesdays", "Thursdays", "Fridays", "Saturdays", "Sundays"];

    /// <summary>An hour outside 0-23 or a weekday outside 1-7 (Monday is 1) uses the default.</summary>
    public static DigestSendTimeText From(int hour, int weekday)
    {
        if (hour is < 0 or > 23) hour = DefaultHour;
        if (weekday is < 1 or > 7) weekday = DefaultWeekday;

        var time = hour switch
        {
            0 => "midnight",
            12 => "midday",
            < 12 => $"{hour}am",
            _ => $"{hour - 12}pm"
        };
        return new DigestSendTimeText($"at {time}", $"on {Days[weekday - 1]} at {time}");
    }
}

/// <summary>Builds <see cref="DigestSendTimeText"/> from the two schedule settings.</summary>
public interface IDigestSendTimeTextProvider
{
    Task<DigestSendTimeText> GetAsync();
}

public sealed class DigestSendTimeTextProvider(ISettingService settings) : IDigestSendTimeTextProvider
{
    public const string HourKey = "Notifications:DigestHour";
    public const string WeekdayKey = "Notifications:DigestWeekday";

    public async Task<DigestSendTimeText> GetAsync() =>
        DigestSendTimeText.From(await settings.GetIntAsync(HourKey), await settings.GetIntAsync(WeekdayKey));
}
