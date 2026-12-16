using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One address's outcome from a multi-address template test send — either attempted
/// (Status carries what happened) or refused by a rate limit (Limit/LimitValue say which).</summary>
public sealed record TemplateTestRecipientResult(
    string MaskedRecipient, TemplateTestSendStatus Status, TemplateTestLimit? Limit, int? LimitValue,
    NotifyMockReason? MockReason);
