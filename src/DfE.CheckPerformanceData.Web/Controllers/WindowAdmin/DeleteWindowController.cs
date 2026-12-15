using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers.WindowAdmin;

/// <summary>
/// Deletes a whole checking window from the window details page.
/// </summary>
/// <remarks>
/// The delete is a soft delete (<see cref="IDeleteWindowService"/>). An admin can restore the
/// window from <see cref="DeletedWindowsController"/>. A GET "are you sure" step comes before the
/// POST, as <see cref="CloseExerciseController"/> does. The admin types the window name to
/// confirm. When the window has requests, the admin must also tick a box to say so.
/// </remarks>
[RequireAdminSection(AdminNavKeys.ManageWindow)]
public sealed class DeleteWindowController(
    IDeleteWindowService deleteService,
    IWindowService windowService) : Controller
{
    /// <summary>Carries the outcome sentence to the notification banner on the windows list.</summary>
    public const string TempDataKey = "DeleteWindowOutcome";

    public const string ConfirmError = "Confirm that you understand the change requests made through this window will be hidden";

    [HttpGet("admin/windows/{id:guid}/delete")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken cancellationToken)
    {
        var window = await windowService.GetByIdAsync(id, cancellationToken);
        if (window is null)
            return NotFound();

        var preview = await deleteService.PreviewAsync(id, cancellationToken);
        return ConfirmView(window, preview, confirmWindowName: null, confirmRequestsDeleted: false);
    }

    [HttpPost("admin/windows/{id:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(
        Guid id, string? confirmWindowName, bool confirmRequestsDeleted, CancellationToken cancellationToken)
    {
        var window = await windowService.GetByIdAsync(id, cancellationToken);
        if (window is null)
            return NotFound();

        // Counted again on the POST: a school may have made a request since the page was drawn,
        // and an admin who saw none must not hide one without being asked.
        var preview = await deleteService.PreviewAsync(id, cancellationToken);
        if (preview.HasRequests && !confirmRequestsDeleted)
            ModelState.AddModelError(nameof(DeleteWindowViewModel.ConfirmRequestsDeleted), ConfirmError);

        // Checked on the POST, not only on the GET: the confirm page does not authorise the delete.
        switch (WindowNameConfirmation.Check(confirmWindowName, window.Title))
        {
            case WindowNameCheck.Missing:
                ModelState.AddModelError(DeleteWindowViewModel.ConfirmWindowNameField, CloseExerciseController.NameRequiredError);
                break;
            case WindowNameCheck.Mismatch:
                ModelState.AddModelError(DeleteWindowViewModel.ConfirmWindowNameField, CloseExerciseController.NameMismatchError);
                break;
        }

        // The page shows no form while a data egress run is in progress. A run that started after
        // the page was drawn is refused by the service below.
        if (!ModelState.IsValid || !preview.CanDelete)
            return ConfirmView(window, preview, confirmWindowName, confirmRequestsDeleted);

        switch (await deleteService.DeleteAsync(id, cancellationToken))
        {
            case DeleteWindowResult.NotFound:
                return NotFound();
            case DeleteWindowResult.EgressRunInProgress:
                return ConfirmView(window, await deleteService.PreviewAsync(id, cancellationToken),
                    confirmWindowName, confirmRequestsDeleted);
        }

        TempData[TempDataKey] = $"{window.Title} deleted. You can restore it from Deleted windows.";
        return Redirect("/admin/windows");
    }

    private ViewResult ConfirmView(
        CheckingWindowDto window, DeleteWindowPreview preview, string? confirmWindowName, bool confirmRequestsDeleted) =>
        View("~/Views/WindowAdmin/Delete.cshtml", new DeleteWindowViewModel
        {
            WindowId = window.Id,
            WindowTitle = window.Title,
            ExerciseCount = window.Exercises.Count,
            Preview = preview,
            ConfirmWindowName = confirmWindowName,
            ConfirmRequestsDeleted = confirmRequestsDeleted
        });
}
