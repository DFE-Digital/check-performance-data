namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// Marks a GET action whose response stays open, such as a server-sent event stream.
/// <see cref="DfE.CheckPerformanceData.Web.Middleware.ImpersonationContextMiddleware"/> releases the
/// session lock before the action runs, so other requests of the same session do not wait for the
/// response to end. After the release, the session of the request refuses each change
/// (<see cref="LongLivedReadSession"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LongLivedReadResponseAttribute : Attribute;
