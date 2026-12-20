using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

/// <summary>Bound form fields only — a separate record from the display view model so posting
/// extra fields (id, key, trigger) cannot change anything the form does not show.</summary>
public sealed record EmailTemplateEditForm
{
    public string? Subject { get; init; }
    public string? Body { get; init; }

    /// <summary>The version number and minor version of the words the page showed, from hidden
    /// fields. A save from a page another editor has since saved over is refused.</summary>
    public int? RevisionVersion { get; init; }
    public int? RevisionMinor { get; init; }

    public TemplateRevision? Revision =>
        RevisionVersion is { } version && RevisionMinor is { } minor ? new TemplateRevision(version, minor) : null;
}
