using DfE.CheckPerformanceData.Application.AdminRequests;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Read-only admin list of the change requests in ONE checking window, showing each one's
// rules-engine outcome, with an optional filter by the window's checking exercises. Each row links
// to a details page for one request (#882).
//
// Reached from the Requests link on each row of /admin/windows, not from the admin nav: a
// service-wide list of every request in every window could not answer the question an admin
// actually has, which is always about one window. Gated on the manage-window section for the
// same reason - whoever may see the windows table may follow its links.
[RequireAdminSection(AdminNavKeys.ManageWindow)]
public sealed class AdminRequestsController(
    IAdminRequestsService service,
    ICurrentUserService currentUser,
    ILogger<AdminRequestsController> logger) : Controller
{
    [HttpGet("admin/windows/{windowId}/requests")]
    public async Task<IActionResult> Index(
        Guid windowId, CheckingExerciseType? exercise, CancellationToken cancellationToken = default)
    {
        // No window, or one that no longer exists: back to the table the link came from, rather
        // than a 404 on a bookmarked or stale URL.
        var result = await service.GetForWindowAsync(windowId, exercise, cancellationToken);
        if (result is null)
            return RedirectToAction("Index", "WindowAdmin");

        return View(result);
    }

    // One request: its facts, decision, trace, answers and uploads. The page shows personal data,
    // so it is not cached.
    [HttpGet("admin/windows/{windowId}/requests/{referenceNumber}")]
    [RequiresNoStore]
    public async Task<IActionResult> Details(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var details = await service.GetDetailsAsync(windowId, referenceNumber, cancellationToken);
        if (details is null)
            return RedirectToAction(nameof(Index), new { windowId });

        return View(details);
    }

    [HttpGet("admin/windows/{windowId}/requests/{referenceNumber}/json")]
    [RequiresNoStore]
    public async Task<IActionResult> Json(
        Guid windowId, string referenceNumber, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var json = await service.GetRequestDocumentJsonAsync(windowId, referenceNumber, cancellationToken);
        if (json is null)
            return NotFound();

        LogAccess("request document", windowId, referenceNumber);
        return View(new AdminRequestJsonViewModel(windowId, referenceNumber, json));
    }

    [HttpGet("admin/windows/{windowId}/requests/{referenceNumber}/evidence/{storedFileName}")]
    [RequiresNoStore]
    public async Task<IActionResult> Evidence(
        Guid windowId, string referenceNumber, string storedFileName, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var file = await service.GetEvidenceAsync(windowId, referenceNumber, storedFileName, cancellationToken);
        if (file is null)
            return NotFound();

        LogAccess("evidence file", windowId, referenceNumber);
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    // Ids only: the request document and the evidence hold personal data, so the log line names
    // the admin, the window and the request, never their content.
    private void LogAccess(string what, Guid windowId, string referenceNumber) =>
        logger.LogInformation(
            "Admin {UserId} opened the {What} of request {Reference} in window {WindowId}",
            currentUser.UserId, what, referenceNumber, windowId);
}

public sealed record AdminRequestJsonViewModel(Guid WindowId, string ReferenceNumber, string Json);
