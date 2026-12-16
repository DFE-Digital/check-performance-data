using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One address's worth of the admin test-email form: a subject and a plain-text body an
/// administrator typed, addressed to one recipient. A multi-address submission calls SendAsync
/// once per address — the rate limits, which decide which addresses are even attempted, are
/// TestSendRateLimits, shared with the template test send.</summary>
public sealed record TestEmailRequest(string To, string Subject, string Body);
