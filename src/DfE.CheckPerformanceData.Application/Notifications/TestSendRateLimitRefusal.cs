
namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What CheckAsync found when a limit refused the attempt — enough for a caller to
/// build its own "try again after {time}" message without knowing which of the four limits it
/// was.</summary>
public sealed record TestSendRateLimitRefusal(TemplateTestLimit Limit, int LimitValue, DateTime ResetsAtUtc);
