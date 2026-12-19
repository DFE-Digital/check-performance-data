namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The revision of a template's words that an edit page showed: the version number and its minor
/// version. Every save of a draft moves the minor version on by one. The edit form posts it back,
/// so a save made from a page that another editor has since saved over is refused, not applied.
/// </summary>
public sealed record TemplateRevision(int VersionId, int MinorVersion);
