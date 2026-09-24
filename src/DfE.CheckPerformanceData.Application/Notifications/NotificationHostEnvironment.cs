namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The hosting environment name and whether it is Development, carried into Application/
/// Persistence without either project taking a dependency on
/// <c>Microsoft.Extensions.Hosting.Abstractions</c>. Built once from <c>IHostEnvironment</c> in the
/// Web host and registered as a singleton — the name cannot change without restarting the process.
///
/// <see cref="AllowsDevelopmentHashKey"/> is deliberately a separate flag from
/// <see cref="IsDevelopment"/>: deployed DEV runs with <c>ASPNETCORE_ENVIRONMENT=Development</c> but
/// does not set <c>Dev:ToolsEnabled</c>, so a committed fallback key gated on IsDevelopment alone
/// would be live in a deployed, publicly reachable environment. Defaults to false, so a caller that
/// builds one without naming a local development host fails closed rather than opting in by
/// omission.
/// </summary>
public sealed record NotificationHostEnvironment(string Name, bool IsDevelopment, bool AllowsDevelopmentHashKey = false);
