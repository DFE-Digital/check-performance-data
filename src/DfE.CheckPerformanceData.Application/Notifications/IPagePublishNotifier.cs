namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Publishing a page and telling the people who follow it, as one decision.
///
/// Publishing never notifies implicitly. An editor fixing a typo must not have to remember to opt
/// out of emailing four thousand schools, so the notify path is a separate action reached from a
/// separate button.
/// </summary>
public interface IPagePublishNotifier
{
    /// <summary>The template key the seeded site-wide email rule points at.</summary>
    const string PageChangedTemplateKey = "page-changed";

    Task<PublishAndNotifyPreview?> PreviewAsync(
        Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many people would actually be emailed if this page were published and notified now —
    /// suppressed and unconfirmed subscribers excluded, the same audience the send itself will
    /// write rows for. What the page editor shows on its publish button, so the number there
    /// matches the one on the confirmation page.
    /// </summary>
    Task<int> CountRecipientsAsync(Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the page editor should offer "publish and notify" at all: the page exists and an
    /// email rule covers it. The page editor never offers what the rules forbid.
    /// </summary>
    Task<bool> CanNotifyAsync(Guid pageNodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes the draft and queues the send, in that order and in one transaction, so a page
    /// can never be announced without actually going live. Each value in
    /// <paramref name="approval"/> is checked again at commit time. A different or missing rule
    /// key or template version gives <see cref="PublishAndNotifyResult.RuleChanged"/>, because the
    /// same rule can point at different words by the time confirm is pressed. When "publish draft"
    /// would make a different page version live, the result is
    /// <see cref="PublishAndNotifyResult.PageVersionChanged"/>. A send above the recipient ceiling
    /// goes ahead only when the editor ticked the explicit confirmation.
    /// </summary>
    Task<PublishAndNotifyOutcome> PublishAndNotifyAsync(
        Guid pageNodeId, PublishAndNotifyApproval approval, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends exactly one email, to the acting editor, rendered from the real template with the real
    /// data. Publishes nothing and queues nothing. The cheapest possible moment to notice a broken
    /// template is before a thousand people see it. <paramref name="sentBy"/> is the editor's
    /// identity, recorded on the email log row.
    /// Counted against the same test-send limits as the other test sends, keyed by
    /// <paramref name="userId"/> (or the address when none is given). Returns
    /// <see cref="PreviewCopyResult.NotSent"/> when a limit refuses or the send fails, and
    /// <see cref="PreviewCopyResult.Suppressed"/> (nothing sent) when the address is suppressed.
    /// </summary>
    Task<PreviewCopyResult> SendMeACopyAsync(
        Guid pageNodeId, string email, string? sentBy = null, string? userId = null,
        CancellationToken cancellationToken = default);
}
