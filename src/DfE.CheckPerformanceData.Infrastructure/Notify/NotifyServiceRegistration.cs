using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

public static class NotifyServiceRegistration
{
    // Outside Production the flag defaults to true, so a fresh dev or test environment never emails
    // anyone. Production never uses the fake: with it, the outbox simulates, so real subscribers'
    // rows are marked sent and nothing is emailed. There the flag defaults to false and "true" stops
    // the host. The DfE test sites run as Development, so they keep the default.
    public static bool ShouldUseFake(IConfiguration configuration)
    {
        var configured = configuration.GetValue<bool?>(SettingKeys.NotifyUseFake);
        if (!IsProduction(configuration)) return configured ?? true;

        if (configured == true)
        {
            throw new InvalidOperationException(
                $"{SettingKeys.NotifyUseFake} is true in Production, which would mark emails sent without sending them. " +
                "Remove the setting or set it to false.");
        }

        return false;
    }

    // ASPNETCORE_ENVIRONMENT reaches configuration as "environment" in both hosts
    // (WebApplication.CreateBuilder), which is what IHostEnvironment reads too.
    public static bool IsProduction(IConfiguration configuration) =>
        string.Equals(configuration[HostDefaults.EnvironmentKey], Environments.Production, StringComparison.OrdinalIgnoreCase);
}
