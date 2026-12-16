namespace DfE.CheckPerformanceData.Application.Notifications;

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
    /// showed. For example, an editor saved a newer version, or saved new words in the same
    /// version. Nothing published, nothing queued.
    /// </summary>
    PageVersionChanged,

    /// <summary>
    /// The page is published, but nobody follows it now, so no email is queued.
    /// </summary>
    PublishedNobodyToNotify
}
