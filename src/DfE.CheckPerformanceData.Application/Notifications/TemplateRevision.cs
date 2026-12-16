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
}
