using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers.WindowAdmin;

/// <summary>
/// Lists the checking windows that an admin deleted (<see cref="DeleteWindowController"/>),
/// restores one, and deletes one permanently.
/// </summary>
/// <remarks>
/// The routes are under <c>admin/deleted-windows</c>, not <c>admin/windows</c>: the
/// <see cref="Common.DeletedWindowFilter"/> blocks every <c>admin/windows</c> route for a deleted
/// window, and these actions must reach one. A permanent delete cannot be undone, so a GET
/// confirm page comes first, and the admin types the window name, as on Delete window.
/// </remarks>
[RequireAdminSection(AdminNavKeys.ManageWindow)]
public sealed class DeletedWindowsController(IDeletedWindowService deletedWindows) : Controller
{
    /// <summary>Carries the outcome sentence to the success banner on this page.</summary>
    public const string TempDataKey = "RestoreWindowOutcome";

    public const string PageView = "~/Views/WindowAdmin/DeletedWindows.cshtml";

    public const string PurgeView = "~/Views/WindowAdmin/PurgeWindow.cshtml";

    /// <summary>
    /// Added to the restore banner when an exercise has ended. The automatic hand-over skips a
    /// deleted window, so its requests may not have been sent.
    /// </summary>
    public const string EndedExerciseAdvice =
        "A checking exercise in this window has ended. Its requests may not have been sent while the window was deleted. " +
        "Check the window summary, and select Send requests for processing if requests are waiting.";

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
        var restored = await deletedWindows.RestoreAsync(id, cancellationToken);
        if (restored is null)
            return NotFound();

        TempData[TempDataKey] = restored.HasEndedExercise
            ? $"{restored.Title} restored. {EndedExerciseAdvice}"
            : $"{restored.Title} restored.";
        return Redirect("/admin/deleted-windows");
    }

    [HttpGet("admin/deleted-windows/{id:guid}/delete")]
    public async Task<IActionResult> ConfirmPurge(Guid id, CancellationToken cancellationToken)
    {
        var window = await deletedWindows.FindAsync(id, cancellationToken);
        if (window is null)
            return NotFound();

        return PurgePage(window, confirmWindowName: null);
    }

    [HttpPost("admin/deleted-windows/{id:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Purge(Guid id, string? confirmWindowName, CancellationToken cancellationToken)
    {
        var window = await deletedWindows.FindAsync(id, cancellationToken);
        if (window is null)
            return NotFound();

        // Checked on the POST, not only on the GET: the confirm page does not authorise the delete.
        switch (WindowNameConfirmation.Check(confirmWindowName, window.Title))
        {
            case WindowNameCheck.Missing:
                ModelState.AddModelError(PurgeWindowViewModel.ConfirmWindowNameField, CloseExerciseController.NameRequiredError);
                return PurgePage(window, confirmWindowName);
            case WindowNameCheck.Mismatch:
                ModelState.AddModelError(PurgeWindowViewModel.ConfirmWindowNameField, CloseExerciseController.NameMismatchError);
                return PurgePage(window, confirmWindowName);
        }

        if (!await deletedWindows.PurgeAsync(id, cancellationToken))
            return NotFound();

        TempData[TempDataKey] = $"{window.Title} permanently deleted.";
        return Redirect("/admin/deleted-windows");
    }

    private ViewResult PurgePage(DeletedWindowDto window, string? confirmWindowName) =>
        View(PurgeView, new PurgeWindowViewModel
        {
            WindowId = window.Id,
            WindowTitle = window.Title,
            ConfirmWindowName = confirmWindowName
        });
}
