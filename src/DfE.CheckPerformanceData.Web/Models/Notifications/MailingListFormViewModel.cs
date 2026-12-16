using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>Create and edit share one view (<c>Edit.cshtml</c>) and one bound shape. In edit mode
/// <see cref="Key"/> travels as a hidden field so a tampered value is detectable — see
/// <c>MailingListAdminController.KeyImmutableMessage</c>.</summary>
public sealed class MailingListFormViewModel
{
    public bool IsNew { get; set; }
    public string? Key { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public NameCollection NameCollection { get; set; } = NameCollection.None;
}
