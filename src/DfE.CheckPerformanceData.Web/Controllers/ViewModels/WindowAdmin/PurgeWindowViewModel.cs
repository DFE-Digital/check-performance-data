namespace DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;

/// <summary>The Permanently delete page for one deleted window.</summary>
public sealed class PurgeWindowViewModel
{
    /// <summary>The form field and the id of its input. The error summary links to the id.</summary>
    public const string ConfirmWindowNameField = "ConfirmWindowName";

    public required Guid WindowId { get; init; }
    public required string WindowTitle { get; init; }

    /// <summary>What the admin typed, shown again after an error so it can be corrected.</summary>
    public string? ConfirmWindowName { get; init; }

    public string FormAction => $"/admin/deleted-windows/{WindowId}/delete";
    public string CancelLink => "/admin/deleted-windows";
}
