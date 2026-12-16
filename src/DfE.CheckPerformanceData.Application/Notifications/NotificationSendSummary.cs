using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One send, as the history index and its drill-in both show it. Never carries a
/// recipient's address — see <see cref="NotificationRecipientRow"/> for why.</summary>
public sealed record NotificationSendSummary
{
    public required Guid Id { get; init; }
    public required DateTime QueuedAtUtc { get; init; }
    public DateTime? FinishedAtUtc { get; init; }
    public required string Subject { get; init; }
    public required string Kind { get; init; }
    public Guid? PageNodeId { get; init; }
    public string? PageTitle { get; init; }
    public string? PagePath { get; init; }
    public Guid? MailingListId { get; init; }
    public string? MailingListName { get; init; }
    public bool PageDeleted { get; init; }
    public Guid? TemplateId { get; init; }
    public string? TemplateName { get; init; }
    public int? TemplateVersion { get; init; }
    public string? RuleKey { get; init; }
    public string? RuleName { get; init; }
    public string? SentBy { get; init; }
    public required int RecipientCount { get; init; }
    public required NotificationSendCounts Counts { get; init; }
    public DateTime? StoppedAtUtc { get; init; }
    public string? StoppedBy { get; init; }

    /// <summary>When the retention purge deleted the recipient rows. The counts then read zero.</summary>
    public DateTime? RecipientsPurgedAtUtc { get; init; }

    public NotificationSendProgress Progress => NotificationSendProgresses.Derive(
        StoppedAtUtc, Counts.Waiting, Counts.InFlight, Counts.Processed, Counts.HeldWaiting);

    public bool CanBeStopped => NotificationSendProgresses.CanBeStopped(
        StoppedAtUtc, Counts.Waiting, Counts.InFlight, Counts.HeldWaiting);

    /// <summary>Some emails failed and the send was not stopped, so they can go back in the
    /// queue. A stopped send stays stopped.</summary>
    public bool CanRetryFailed => Counts.Failed > 0 && StoppedAtUtc is null;
}
