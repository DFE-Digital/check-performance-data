using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Web.Authentication;

// Whether dev impersonation exists in this host at all: the Dev:ToolsEnabled flag (local dev and
// ephemeral PR/review apps) and never Production. One definition, so the scheme's registration and
// every page that offers something only an impersonated session can use cannot disagree.
public static class DevImpersonationAvailability
{
    public static bool IsEnabled(IConfiguration configuration, IHostEnvironment environment) =>
        !environment.IsProduction() && configuration.GetValue<bool>(SettingKeys.DevToolsEnabled);
}
