namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the confirmation page needs to describe the send it is about to authorise.</summary>
public sealed record PublishAndNotifyPreview
{
    public required Guid PageNodeId { get; init; }
    public required string PageTitle { get; init; }
    public required string PagePath { get; init; }

    /// <summary>The page version number that publishing now would make live. Null when the page has no version.</summary>
    public int? TargetVersion { get; init; }

    /// <summary>How many people would be emailed. The figure the editor is asked to approve.</summary>
    public required int WatcherCount { get; init; }

    /// <summary>The subject line as it will actually be sent, placeholders filled.</summary>
    public string? Subject { get; init; }

    /// <summary>The rendered body, for the preview pane.</summary>
    public string? Body { get; init; }

    /// <summary>Null when no template has been published — the send cannot go ahead.</summary>
    public Guid? TemplateVersionId { get; init; }

    public string? TemplateName { get; init; }
    public int? TemplateVersion { get; init; }

    /// <summary>Null when no email rule covers this page — nobody can be notified about it.</summary>
    public string? RuleKey { get; init; }
    public string? RuleName { get; init; }

    /// <summary>
    /// The configured backstop on how many people a single send may reach without an explicit
    /// confirmation (<see cref="Application.Settings.SettingKeys.NotificationsMaxRecipientsPerSend"/>).
    /// Carried on the preview so the confirmation screen can warn before the send exists.
    /// </summary>
    public required int RecipientCeiling { get; init; }
}

public enum PublishAndNotifyResult
{
    Published,

    /// <summary>
    /// The live watcher count moved too far from the one the editor was shown. Nothing published,
    /// nothing queued — the editor approved a number, not a button.
    /// </summary>
    CountDrifted,

    /// <summary>No published template, so there are no words to send. Nothing published.</summary>
    NoTemplate,

    /// <summary>The page no longer exists.</summary>
    NoSuchPage,

    /// <summary>No enabled email rule with a published template covers this page. Nothing published.</summary>
    NoRule,

    /// <summary>
    /// The rule that applies to this page changed after the confirmation screen loaded — a
    /// different rule, or the same rule pointing at different words. Nothing published: the editor
    /// approved specific words, and a re-scoped rule is a different decision to take again.
    /// </summary>
    RuleChanged,

    /// <summary>
    /// More people than the configured ceiling, and the editor did not confirm the size
    /// explicitly. Nothing published, nothing queued.
    /// </summary>
    RecipientCeilingExceeded,

    /// <summary>
    /// This version of the page is already announced by a send that was not stopped. Nothing
    /// published again, nothing queued. A double click or a second editor gets this result.
    /// </summary>
    AlreadyAnnounced,

    /// <summary>
    /// The page version that "publish draft" makes live is not the version the confirmation screen
    /// showed. For example, an editor saved a newer version. Nothing published, nothing queued.
    /// </summary>
    PageVersionChanged
}

/// <summary>
/// What the editor saw and approved on the confirmation screen. Each value is checked again when
/// the editor confirms. A value that changed refuses the send.
/// </summary>
/// <param name="Count">The number of people the screen showed.</param>
/// <param name="RuleKey">The key of the email rule the screen showed.</param>
/// <param name="TemplateVersionId">The template version the screen rendered.</param>
/// <param name="TargetVersion">The page version the screen named. Null when it named none.</param>
/// <param name="OverrideCeiling">True when the editor confirmed a send above the ceiling.</param>
public sealed record PublishAndNotifyApproval(
    int Count, string? RuleKey, Guid? TemplateVersionId, int? TargetVersion, bool OverrideCeiling = false);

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
    /// Publishes the draft and queues the send, as the overload below does. It also checks the
    /// approved page version: when "publish draft" would make a different version live, the send
    /// is refused with <see cref="PublishAndNotifyResult.PageVersionChanged"/>. The confirm page
    /// uses this overload.
    /// </summary>
    Task<PublishAndNotifyResult> PublishAndNotifyAsync(
        Guid pageNodeId, PublishAndNotifyApproval approval, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes the draft and queues the send, in that order and in one transaction, so a page
    /// can never be announced without actually going live. This overload does not check the page
    /// version. Use the overload that takes a <see cref="PublishAndNotifyApproval"/>.
    /// </summary>
    /// <param name="approvedRuleKey">
    /// The rule the confirmation screen showed. When the rule that actually applies at commit time
    /// has a different key — or is missing altogether — the send is refused with
    /// <see cref="PublishAndNotifyResult.RuleChanged"/> — the same reasoning as the count-drift
    /// guard.
    /// </param>
    /// <param name="approvedTemplateVersionId">
    /// The template version the confirmation screen rendered. The same rule can point at different
    /// words by the time confirm is pressed — re-scoped to another template, or republished with a
    /// newer version — so the key matching is not enough on its own; a mismatch here is also
    /// <see cref="PublishAndNotifyResult.RuleChanged"/>.
    /// </param>
    /// <param name="overrideCeiling">
    /// True when the editor ticked the explicit confirmation that a send above the configured
    /// recipient ceiling should go ahead anyway.
    /// </param>
    Task<PublishAndNotifyResult> PublishAndNotifyAsync(
        Guid pageNodeId, int approvedCount, string? approvedRuleKey, Guid? approvedTemplateVersionId,
        string? userId, bool overrideCeiling = false, CancellationToken cancellationToken = default);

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

/// <summary>What happened to the "send me a copy" preview.</summary>
public enum PreviewCopyResult { Sent, NotSent, Suppressed }
