using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Every email the service has tried to send, by any route, whether it went or not. An email that
// did not go can be tried again from here, which uses the configuration as it is now — usually
// whatever stopped it the first time has since been put right. Any row can be deleted.
//
// The status filter, search and page travel with every link and form on these pages, so resending or
// deleting from page three of the failed emails comes back to page three of the failed emails.
[RequireAdminSection(AdminNavKeys.EmailLog)]
public sealed class EmailLogController(
    IEmailLog log,
    IEmailLogResender resender,
    ISettingService settings,
    ISubscriberDirectory subscribers,
    IAdminAccessPolicy access) : Controller
{
    private const string ResultBannerKey = "EmailLogResult";
    private const string ResultBannerKindKey = "EmailLogResultKind";

    [HttpGet("/admin/notifications/email-log")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? status, string? q, string? page, CancellationToken ct)
    {
        // The page shows recipient email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var search = EmailLogListQuery.NormaliseSearch(q);
        var outcome = EmailLogListQuery.ParseOutcome(status);
        var pageSize = await ResolvePageSizeAsync();
        var pageNumber = EmailLogListQuery.ParsePage(page);

        var result = await log.ListAsync(pageNumber, pageSize, outcome, search.Length > 0 ? search : null, ct);
        var totalPages = TotalPages(result.Total, pageSize);
        if (pageNumber > totalPages && totalPages > 0)
        {
            result = await log.ListAsync(totalPages, pageSize, outcome, search.Length > 0 ? search : null, ct);
            pageNumber = totalPages;
        }

        var canOpenSubscribers = await access.CanAccessAsync(User, AdminNavKeys.Subscribers);
        var ids = canOpenSubscribers
            ? await subscribers.FindIdsByAddressesAsync(
                result.Entries.Select(e => e.Recipient).Distinct().ToList(), ct)
            : new Dictionary<string, Guid>();

        ViewData["AdminWide"] = true;
        return View(new EmailLogIndexViewModel
        {
            Page = result,
            Status = EmailLogListQuery.ToStatus(outcome),
            Search = search,
            CurrentPage = pageNumber,
            TotalPages = totalPages,
            CanOpenSubscribers = canOpenSubscribers,
            CanOpenSends = await access.CanAccessAsync(User, AdminNavKeys.NotificationSends),
            CanManage = await access.CanAccessAsync(User, AdminNavKeys.EmailLogManage),
            SubscriberIds = ids
        });
    }

    [HttpGet("/admin/notifications/email-log/{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Detail(Guid id, string? status, string? q, string? page, CancellationToken ct)
    {
        // The page shows recipient email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var entry = await log.GetAsync(id, ct);
        if (entry is null) return NotFound();

        var original = entry.ResendOfId is { } originalId ? await log.GetAsync(originalId, ct) : null;

        var canOpenSubscribers = await access.CanAccessAsync(User, AdminNavKeys.Subscribers);
        Guid? subscriberId = null;
        if (canOpenSubscribers)
        {
            var ids = await subscribers.FindIdsByAddressesAsync([entry.Recipient], ct);
            subscriberId = ids.TryGetValue(entry.Recipient, out var found) ? found : null;
        }

        ViewData["AdminWide"] = true;
        return View(DetailModel(
            entry, status, q, page, original, canOpenSubscribers, subscriberId,
            await access.CanAccessAsync(User, AdminNavKeys.NotificationSends),
            await access.CanAccessAsync(User, AdminNavKeys.EmailLogManage)));
    }

    [HttpPost("/admin/notifications/email-log/{id:guid}/resend")]
    [RequireAdminSection(AdminNavKeys.EmailLogManage)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Resend(Guid id, string? status, string? q, string? page, CancellationToken ct)
    {
        Response.NoStore();

        var result = await resender.ResendAsync(id, User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, ct);

        switch (result.Status)
        {
            case EmailLogResendStatus.NotFound:
                return NotFound();

            case EmailLogResendStatus.Sent:
                TempData[ResultBannerKey] = "Email sent again. It is in the log as a new entry.";
                TempData[ResultBannerKindKey] = "success";
                break;

            case EmailLogResendStatus.NotSent:
                TempData[ResultBannerKey] = WithDetail("The email was not sent.", result.Detail);
                TempData[ResultBannerKindKey] = "important";
                break;

            case EmailLogResendStatus.Failed:
                TempData[ResultBannerKey] = WithDetail("The email could not be sent.", result.Detail);
                TempData[ResultBannerKindKey] = "important";
                break;

            default:
                TempData[ResultBannerKey] = WithDetail("This email cannot be resent.", result.Detail);
                TempData[ResultBannerKindKey] = "important";
                break;
        }

        return new SeeOtherRedirectResult(EmailLogListQuery.ListUrl(status, page, q));
    }

    // A plain confirmation page rather than a script-driven dialogue: no JavaScript runs on the
    // notification admin pages, and deleting a row cannot be undone.
    [HttpGet("/admin/notifications/email-log/{id:guid}/delete")]
    [RequireAdminSection(AdminNavKeys.EmailLogManage)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmDelete(Guid id, string? status, string? q, string? page, CancellationToken ct)
    {
        // The page shows recipient email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var entry = await log.GetAsync(id, ct);
        if (entry is null) return NotFound();

        return View(DetailModel(entry, status, q, page));
    }

    [HttpPost("/admin/notifications/email-log/{id:guid}/delete")]
    [RequireAdminSection(AdminNavKeys.EmailLogManage)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Delete(Guid id, string? status, string? q, string? page, CancellationToken ct)
    {
        Response.NoStore();

        if (!await log.DeleteAsync(id, ct)) return NotFound();

        TempData[ResultBannerKey] = "Email log entry deleted";
        TempData[ResultBannerKindKey] = "success";
        return new SeeOtherRedirectResult(EmailLogListQuery.ListUrl(status, page, q));
    }

    private static EmailLogDetailViewModel DetailModel(
        EmailLogEntryView entry, string? status, string? q, string? page,
        EmailLogEntryView? original = null, bool canOpenSubscribers = false, Guid? subscriberId = null,
        bool canOpenSends = false, bool canManage = false) => new()
    {
        CanOpenSubscribers = canOpenSubscribers,
        SubscriberId = subscriberId,
        CanOpenSends = canOpenSends,
        CanManage = canManage,
        Entry = entry,
        Original = original,
        OriginalDeleted = entry.ResendOfId is not null && original is null,
        Search = EmailLogListQuery.NormaliseSearch(q),
        Status = EmailLogListQuery.ToStatus(EmailLogListQuery.ParseOutcome(status)),
        CurrentPage = EmailLogListQuery.ParsePage(page)
    };

    private static string WithDetail(string summary, string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? summary : $"{summary} {detail}";

    // Floored at 1, no upper clamp: an admin setting is trusted, the same convention every other
    // paged-rows setting in this codebase already follows.
    private async Task<int> ResolvePageSizeAsync()
    {
        var size = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        return AdminListPaging.Size(size);
    }

    private static int TotalPages(int total, int pageSize) =>
        pageSize <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
}
