using DfE.CheckPerformanceData.Application.Notifications.Statistics;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The counts behind a send's progress tag, and the delivery outcomes for whatever has
/// actually been attempted. <paramref name="Skipped"/> already excludes duplicate-address rows —
/// they were never sendable, so they are not part of what the drain has "processed" — and those
/// are reported separately as <paramref name="Duplicates"/>. Rows held for a summary email are in
/// <paramref name="Held"/> and are not in <paramref name="Skipped"/> either.
/// <paramref name="HeldWaiting"/> is the part of those changes that no summary has taken yet.</summary>
public sealed record NotificationSendCounts(
    int Waiting, int InFlight, int Sent, int Failed, int Skipped, int Duplicates, DeliveryBreakdown Delivery,
    int Held = 0, int HeldWaiting = 0)
{
    public int Processed => Sent + Failed + Skipped;
}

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

public sealed record NotificationSendPage(IReadOnlyList<NotificationSendSummary> Sends, int Total);

/// <summary>One page that has at least one send, for the history's page filter. A deleted page is
/// still listed, so its sends stay reachable.</summary>
public sealed record NotificationSendPageOption(Guid Id, string Title, bool Deleted);

/// <summary>One recipient row, already masked — the service never returns a full address, so no
/// view further down the chain can show one by accident.</summary>
public sealed record NotificationRecipientRow(
    Guid Id, string MaskedEmail, string Status, string? SkipReason,
    DeliveryOutcome? Delivery, int Attempts, string? LastError, DateTime? SentAtUtc, DateTime? NextAttemptAtUtc);

public sealed record NotificationRecipientPage(IReadOnlyList<NotificationRecipientRow> Rows, int Total);

/// <summary>
/// Reads the record of every email a page-change send has attempted: how far each got, what was
/// delivered, and what failed. The one place the index and the drill-in both read from, so they
/// cannot disagree about what happened to a send.
/// </summary>
public interface INotificationSendHistory
{
    /// <summary>Newest first. When <paramref name="pageNodeId"/> is set, only that page's sends are
    /// listed and counted.</summary>
    Task<NotificationSendPage> ListAsync(
        int page, int pageSize, Guid? pageNodeId = null, CancellationToken ct = default);

    /// <summary>Every page that has at least one send, deleted pages included, ordered by title.</summary>
    Task<IReadOnlyList<NotificationSendPageOption>> ListPagesWithSendsAsync(CancellationToken ct = default);

    Task<NotificationSendSummary?> GetAsync(Guid sendId, CancellationToken ct = default);

    Task<NotificationRecipientPage> GetRecipientsAsync(
        Guid sendId, RecipientStateFilter filter, int page, int pageSize, CancellationToken ct = default);
}
