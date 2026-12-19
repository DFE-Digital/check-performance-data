using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Registered in both hosts: every email either of them tries to send is logged, and the worker opts
// out of the shared persistence registrations, so it names this one itself.
public static class EmailLogRegistration
{
    public static IServiceCollection AddEmailLog(this IServiceCollection services)
    {
        // Singleton, so the singleton journey sender can record through it too; it opens a scope,
        // and so a database context of its own, per call.
        services.TryAddSingleton<IEmailLog, EmailLog>();

        return services;
    }
}
