using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed class DigestSendTimeTextProvider(ISettingService settings) : IDigestSendTimeTextProvider
{
    public async Task<DigestSendTimeText> GetAsync() =>
        DigestSendTimeText.From(await settings.GetIntAsync(SettingKeys.NotificationsDigestHour), await settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday));
}
