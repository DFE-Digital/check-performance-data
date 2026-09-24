namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the confirmation page needs to describe the send it is about to authorise.</summary>
public sealed record PublishAndNotifyPreview
{
    public required Guid PageNodeId { get; init; }
    public required string PageTitle { get; init; }
    public required string PagePath { get; init; }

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
    NoSuchPage
}

/// <summary>
/// Publishing a page and telling the people who follow it, as one decision.
///
/// Publishing never notifies implicitly. An editor fixing a typo must not have to remember to opt
/// out of emailing four thousand schools, so the notify path is a separate action reached from a
/// separate button.
/// </summary>
public interface IPagePublishNotifier
{
    /// <summary>The template key this module renders page-change emails from.</summary>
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
    /// Publishes the draft and queues the send, in that order and in one transaction, so a page
    /// can never be announced without actually going live.
    /// </summary>
    Task<PublishAndNotifyResult> PublishAndNotifyAsync(
        Guid pageNodeId, int approvedCount, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends exactly one email, to the acting editor, rendered from the real template with the real
    /// data. Publishes nothing and queues nothing. The cheapest possible moment to notice a broken
    /// template is before a thousand people see it.
    /// </summary>
    Task<bool> SendMeACopyAsync(
        Guid pageNodeId, string email, CancellationToken cancellationToken = default);
}
