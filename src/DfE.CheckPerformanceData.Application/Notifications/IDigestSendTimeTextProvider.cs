using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Builds <see cref="DigestSendTimeText"/> from the two schedule settings.</summary>
public interface IDigestSendTimeTextProvider
{
    Task<DigestSendTimeText> GetAsync();
}
