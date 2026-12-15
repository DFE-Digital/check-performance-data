using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The London send time of each summary email, in words, for the preference hint.</summary>
public sealed record DigestSendTimeText(string Daily, string Weekly)
{
    private static readonly string[] Days =
        ["Mondays", "Tuesdays", "Wednesdays", "Thursdays", "Fridays", "Saturdays", "Sundays"];

    /// <summary>The words for the default schedule.</summary>
    public static DigestSendTimeText Default { get; } =
        From(DigestSchedule.DefaultHour, DigestSchedule.DefaultWeekday);

    /// <summary>An hour outside 0-23 or a weekday outside 1-7 (Monday is 1) uses the default.</summary>
    public static DigestSendTimeText From(int hour, int weekday)
    {
        hour = DigestSchedule.HourOrDefault(hour);
        weekday = DigestSchedule.WeekdayOrDefault(weekday);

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
    public async Task<DigestSendTimeText> GetAsync() =>
        DigestSendTimeText.From(await settings.GetIntAsync(SettingKeys.NotificationsDigestHour), await settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday));
}
