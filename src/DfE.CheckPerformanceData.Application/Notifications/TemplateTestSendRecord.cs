using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One row for the "recent test sends" table, already shaped for display.</summary>
public sealed record TemplateTestSendRecord(
    DateTime SentAtUtc, string SentBy, int VersionNumber, string RecipientKind,
    string MaskedRecipient, string Fingerprint, string Outcome);
