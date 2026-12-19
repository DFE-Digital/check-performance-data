using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The one gate of the two Notify test endpoints: DevNotifyEmailsController reads the development
// capture, and DevNotifyDigestController runs a summary gather now. Both controllers call this, so
// their checks cannot drift apart. The gate is open only when all of these are true:
//
// - Dev:ToolsEnabled is on, like the other Dev*Controller classes;
// - the host is not Production (a hard guard);
// - the development capture is on, so the host is set up to send through the console fake;
// - no real Notify key is in use, including one typed in the admin area.
//
// The digest endpoint does not read the capture. The capture check applies to it all the same: a
// host that is not set up for the fake could send a summary to real subscribers. The end-to-end
// test that calls the digest endpoint reads the capture first, and skips without it.
public static class DevNotifyGate
{
    public static async Task<bool> IsOpenAsync(
        IConfiguration configuration, IHostEnvironment environment, IDevNotifyCapture capture,
        INotifyRuntime runtime, CancellationToken cancellationToken) =>
        configuration.GetValue<bool>(SettingKeys.DevToolsEnabled)
        && !environment.IsProduction()
        && capture.IsEnabled
        && (await runtime.GetStateAsync(cancellationToken)).KeySource == ValueSource.None;
}
