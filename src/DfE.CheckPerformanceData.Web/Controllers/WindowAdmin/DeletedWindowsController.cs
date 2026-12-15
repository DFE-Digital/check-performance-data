using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers.WindowAdmin;

/// <summary>
/// Lists the checking windows that an admin deleted (<see cref="DeleteWindowController"/>), and
/// restores one.
/// </summary>
/// <remarks>
/// The routes are under <c>admin/deleted-windows</c>, not <c>admin/windows</c>: the
/// <see cref="Common.DeletedWindowFilter"/> blocks every <c>admin/windows</c> route for a deleted
/// window, and restore must reach one.
/// </remarks>
[RequireAdminSection(AdminNavKeys.ManageWindow)]
public sealed class DeletedWindowsController(IDeletedWindowService deletedWindows) : Controller
{
    /// <summary>Carries the outcome sentence to the success banner on this page.</summary>
    public const string TempDataKey = "RestoreWindowOutcome";

    public const string PageView = "~/Views/WindowAdmin/DeletedWindows.cshtml";

    [HttpGet("admin/deleted-windows")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(PageView, new DeletedWindowsViewModel
        {
            Windows = await deletedWindows.ListAsync(cancellationToken)
        });

    [HttpPost("admin/deleted-windows/{id:guid}/restore")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(Guid id, CancellationToken cancellationToken)
    {
        var title = await deletedWindows.RestoreAsync(id, cancellationToken);
        if (title is null)
            return NotFound();

        TempData[TempDataKey] = $"{title} restored.";
        return Redirect("/admin/deleted-windows");
    }
}
