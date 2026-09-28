using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Registered in both hosts (see NotifyRuntime, Infrastructure) so a settings change made through
// the web admin area takes effect in the worker's outbox drain on its next pass, with no restart.
public static class NotifyServiceSettingsRegistration
{
    public static IServiceCollection AddNotifyServiceSettingsStore(this IServiceCollection services)
    {
        services.AddScoped<INotifyServiceSettingsStore, NotifyServiceSettingsStore>();

        return services;
    }
}
