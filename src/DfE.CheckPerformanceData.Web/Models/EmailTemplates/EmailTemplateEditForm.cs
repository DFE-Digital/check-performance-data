using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

/// <summary>Bound form fields only — a separate record from the display view model so posting
/// extra fields (id, key, trigger) cannot change anything the form does not show.</summary>
public sealed record EmailTemplateEditForm
{
    public string? Subject { get; init; }
    public string? Body { get; init; }
}
