namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The hosting environment name and whether it is Development, carried into Application/
/// Persistence without either project taking a dependency on
/// <c>Microsoft.Extensions.Hosting.Abstractions</c>. Built once from <c>IHostEnvironment</c> in the
/// Web host and registered as a singleton — the name cannot change without restarting the process.
/// </summary>
public sealed record NotificationHostEnvironment(string Name, bool IsDevelopment);
