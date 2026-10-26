using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Configuration;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

public static class NotifyServiceRegistration
{
    public static bool ShouldUseFake(IConfiguration configuration) =>
        configuration.GetValue(SettingKeys.NotifyUseFake, defaultValue: true);
}
