using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Reviewing and lifting the addresses the delivery-status reconciler has automatically suppressed.
// The list is gated by the mailing-lists grant: the people who manage list membership are the people
// who deal with an address that stops working. Lifting also needs the Subscribers grant, because it
// turns email to an address back on, which is what that key controls. The route sits outside
// /admin/notifications/lists/... on purpose — a list keyed "suppressed" would otherwise shadow it.
[RequireAdminSection(AdminNavKeys.MailingLists)]
public sealed class NotificationSuppressionsController(
    ISuppressionService suppressions, ICurrentUserService currentUser, IAdminAccessPolicy access,
    ISettingService settings) : Controller
{
    private const string ResultBannerKey = "SuppressionsResult";
    private const string NoticeKey = "SuppressionsNotice";

    [HttpGet("admin/notifications/suppressions")]
    [RequiresNoStore]
    public async Task<IActionResult> Index([FromQuery] int page, CancellationToken cancellationToken)
    {
        // The page lists email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var pageSize = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        var rows = await suppressions.ListAsync(page, pageSize, cancellationToken);
        var addressCount = await suppressions.CountAsync(cancellationToken);
        var manualCount = await suppressions.CountManualAsync(cancellationToken);

        return View(new SuppressionsIndexViewModel
        {
            Rows = rows.Select(ToRow),
            AddressCount = addressCount,
            ManualCount = manualCount,
            CanLift = await access.CanAccessAsync(User, AdminNavKeys.Subscribers)
        });
    }

    [HttpGet("admin/notifications/suppressions/{subscriberId:guid}/lift")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmLift(Guid subscriberId, CancellationToken cancellationToken)
    {
        // The page shows the subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var row = await suppressions.GetAsync(subscriberId, cancellationToken);
        if (row is null) return NotFound();

        return View(new ConfirmLiftViewModel
        {
            SubscriberId = row.SubscriberId,
            Email = row.Email,
            ReasonText = SuppressionReasonText.For(row.Reason),
            SuppressedAtUtc = row.SuppressedAtUtc
        });
    }

    [HttpPost("admin/notifications/suppressions/{subscriberId:guid}/lift")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Lift(Guid subscriberId, string? expectedEmail, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var result = await suppressions.UnsuppressAsync(
            subscriberId, currentUser.UserId, expectedEmail, cancellationToken);

        if (result.Outcome == UnsuppressOutcome.RefusedBlocked)
        {
            TempData[ResultBannerKey] =
                $"{RecipientMask.Mask(result.Email ?? string.Empty)} asked never to be contacted again. Erase their data to allow email once more.";
            return RedirectToAction(nameof(Index));
        }

        if (result.Outcome == UnsuppressOutcome.AddressChanged)
        {
            // The address on the row is not the one the admin confirmed. Show the page again so the
            // decision is made on the address that is there now.
            TempData[NoticeKey] = "The address for this subscriber changed while you were looking at it. Check it and confirm again.";
            return RedirectToAction(nameof(ConfirmLift), new { subscriberId });
        }

        if (result.Outcome == UnsuppressOutcome.NothingToLift) return NotFound();

        TempData[ResultBannerKey] = $"Suppression lifted for {RecipientMask.Mask(result.Email ?? string.Empty)}. They will be included in the next send.";
        return RedirectToAction(nameof(Index));
    }

    private static SuppressedRowViewModel ToRow(SuppressedSubscriber s) => new()
    {
        SubscriberId = s.SubscriberId,
        Email = s.Email,
        ReasonText = SuppressionReasonText.For(s.Reason),
        SuppressedAtUtc = s.SuppressedAtUtc,
        SignedIn = s.SignedIn
    };
}
