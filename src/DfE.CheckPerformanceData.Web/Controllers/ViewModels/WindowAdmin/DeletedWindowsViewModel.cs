using DfE.CheckPerformanceData.Application.WindowManagement;

namespace DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;

/// <summary>The Deleted windows page: each deleted window.</summary>
public sealed class DeletedWindowsViewModel
{
    public required IReadOnlyList<DeletedWindowDto> Windows { get; init; }
}
