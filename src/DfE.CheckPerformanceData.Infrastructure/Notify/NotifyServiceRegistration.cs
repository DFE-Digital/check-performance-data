using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

public static class NotifyServiceRegistration
{
    // Outside Production the flag defaults to true, so a fresh dev or test environment never emails
    // anyone. Production never uses the fake: with it and no key, the outbox simulates, so real
    // subscribers' rows are marked sent and nothing is emailed. Without it, emails wait in the
    // queue until an admin adds a key. The flag is ignored there and never stops the host,
    // because the API key is optional. The DfE test sites run as Development, so they keep the default.
    public static bool ShouldUseFake(IConfiguration configuration) =>
        !IsProduction(configuration) && configuration.GetValue(SettingKeys.NotifyUseFake, defaultValue: true);

    // ASPNETCORE_ENVIRONMENT reaches configuration as "environment" in both hosts
    // (WebApplication.CreateBuilder), which is what IHostEnvironment reads too. A missing or blank
    // value counts as Production, as the host itself does, so a misconfigured live site never
    // falls back to the fake.
    public static bool IsProduction(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration[HostDefaults.EnvironmentKey])
        || string.Equals(configuration[HostDefaults.EnvironmentKey], Environments.Production, StringComparison.OrdinalIgnoreCase);
}
