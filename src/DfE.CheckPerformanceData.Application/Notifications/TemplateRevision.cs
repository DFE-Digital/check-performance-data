namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The revision of a template's words that an edit page showed: the version number and its minor
/// version. Every save of a draft moves the minor version on by one. The edit form posts it back,
/// so a save made from a page that another editor has since saved over is refused, not applied.
/// </summary>
public sealed record TemplateRevision(int VersionId, int MinorVersion);

public static class TemplateRevisionMessages
{
    /// <summary>Shown on the edit page when a save or a publish comes from a stale page.</summary>
    public const string StaleSave =
        "Someone else saved this email after you opened it. Copy your changes, reload the page and make them again";

    /// <summary>Shown when another editor saved or published the draft between this editor's save
    /// and this editor's publish.</summary>
    public const string ChangedWhilePublishing =
        "Someone else changed this email while you were publishing it. Check the words and publish again";

    /// <summary>True for the errors that mean another editor's words are now in the draft.</summary>
    public static bool IsAboutAnotherEditor(TemplateValidationError error) =>
        error.Message is StaleSave or ChangedWhilePublishing;
}
