namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One row of the email log for the address. <paramref name="Id"/> is the log entry id.</summary>
public sealed record SubscriberRecentEmailRow(
    Guid Id, DateTime CreatedAtUtc, string Subject, string TemplateKey, EmailLogOutcome Outcome,
    string? ClientReference = null);
