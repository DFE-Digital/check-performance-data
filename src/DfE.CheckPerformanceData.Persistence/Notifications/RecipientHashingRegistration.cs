using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// One registration shared by both hosts, so a future caller in either one can never hit a
// missing-registration crash — the worker resolves nothing from this today, but the module's
// registration is the single source of truth for it rather than each host repeating its own copy.
public static class RecipientHashingRegistration
{
    public static IServiceCollection AddNotificationRecipientHashing(this IServiceCollection services)
    {
        services.TryAddSingleton<TimeProvider>(UkTimeProvider.Instance);
        services.AddSingleton<RecipientHashKeyStore>();
        services.AddSingleton<IRecipientHashKeyStore>(sp => sp.GetRequiredService<RecipientHashKeyStore>());
        services.AddScoped<IRecipientHasher, HmacRecipientHasher>();

        return services;
    }
}
