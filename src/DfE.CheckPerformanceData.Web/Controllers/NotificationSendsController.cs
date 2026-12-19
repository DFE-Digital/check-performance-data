using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The record of every email sent to subscribers and how far each got. Read-only for anyone
// holding the send-history grant; stopping a send additionally needs the grant that lets someone
// start one, because whoever may start a send may stop one.
[RequireAdminSection(AdminNavKeys.NotificationSends)]
public sealed class NotificationSendsController(
    INotificationSendHistory history,
    INotificationOutbox outbox,
    ISettingService settings,
    IAdminAccessPolicy access,
    ICurrentUserService currentUser) : Controller
{
    private const string ResultBannerKey = "SendHistoryResult";
    private const string ResultBannerKindKey = "SendHistoryResultKind";
    private const int DefaultPageSize = 20;

    // The audit actor is the sign-in subject, the same identifier
    // ICurrentUserService.UserId gives every other notification admin action.
    private string? AuditActor => currentUser.UserId;

    [HttpGet("/admin/notifications/sends")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? page, string? pageId, CancellationToken ct)
    {
        Response.NoStore();
        var pageSize = await ResolvePageSizeAsync();
        var pageNumber = ParsePage(page);
        var pageFilter = ParsePageFilter(pageId);

        var result = await history.ListAsync(pageNumber, pageSize, pageFilter, ct);
        var totalPages = TotalPages(result.Total, pageSize);
        if (pageNumber > totalPages && totalPages > 0)
        {
            result = await history.ListAsync(totalPages, pageSize, pageFilter, ct);
            pageNumber = totalPages;
        }

        var model = new NotificationSendsIndexViewModel
        {
            Page = result,
            CurrentPage = pageNumber,
            TotalPages = totalPages,
            PageFilterId = pageFilter,
            PageOptions = await history.ListPagesWithSendsAsync(ct),
            CanOpenPages = await access.CanAccessAsync(User, AdminNavKeys.ContentPages),
            CanOpenTemplates = await access.CanAccessAsync(User, AdminNavKeys.NotificationTemplates),
            CanOpenEmailLog = await access.CanAccessAsync(User, AdminNavKeys.EmailLog)
        };
        ViewData["AdminWide"] = true;
        return View(model);
    }

    [HttpGet("/admin/notifications/sends/{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Detail(Guid id, string? state, string? page, string? pageId, CancellationToken ct)
    {
        // The page lists recipients, so it must not stay in a shared cache.
        Response.NoStore();

        var send = await history.GetAsync(id, ct);
        if (send is null) return NotFound();

        var pageSize = await ResolvePageSizeAsync();
        var filter = NotificationRecipientStates.ParseFilter(state);
        var pageNumber = ParsePage(page);

        var recipients = await history.GetRecipientsAsync(id, filter, pageNumber, pageSize, ct);
        var totalPages = TotalPages(recipients.Total, pageSize);
        if (pageNumber > totalPages && totalPages > 0)
        {
            recipients = await history.GetRecipientsAsync(id, filter, totalPages, pageSize, ct);
            pageNumber = totalPages;
        }

        var model = new NotificationSendDetailViewModel
        {
            Send = send,
            Recipients = recipients,
            Filter = filter,
            CurrentPage = pageNumber,
            TotalPages = totalPages,
            PageSize = pageSize,
            PageFilterId = ParsePageFilter(pageId),
            CanStop = send.CanBeStopped && await access.CanAccessAsync(User, AdminNavKeys.NotificationSend),
            CanRetryFailed = send.CanRetryFailed && await access.CanAccessAsync(User, AdminNavKeys.NotificationSend),
            CanOpenPages = await access.CanAccessAsync(User, AdminNavKeys.ContentPages),
            CanOpenTemplates = await access.CanAccessAsync(User, AdminNavKeys.NotificationTemplates),
            CanOpenRules = await access.CanAccessAsync(User, AdminNavKeys.NotificationRules),
            CanOpenSuppressions = await access.CanAccessAsync(User, AdminNavKeys.MailingLists),
            CanOpenEmailLog = await access.CanAccessAsync(User, AdminNavKeys.EmailLog)
        };
        ViewData["AdminWide"] = true;
        return View(model);
    }

    // The no-JavaScript fallback for the stop confirmation modal: a plain GET page that posts to
    // the same action the modal's form does. Stopping a mistaken send is the one admin action here
    // that must always work, whether or not the browser runs the modal's script.
    [HttpGet("/admin/notifications/sends/{id:guid}/stop")]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmStop(Guid id, CancellationToken ct)
    {
        Response.NoStore();
        var send = await history.GetAsync(id, ct);
        if (send is null) return NotFound();
        if (!send.CanBeStopped) return Redirect($"/admin/notifications/sends/{id}");

        return View(new NotificationSendStopViewModel { Send = send });
    }

    [HttpPost("/admin/notifications/sends/{id:guid}/stop")]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Stop(Guid id, CancellationToken ct)
    {
        Response.NoStore();

        var outcome = await outbox.CancelAsync(id, AuditActor, ct);

        switch (outcome.Result)
        {
            case SendStopResult.NotFound:
                return NotFound();

            case SendStopResult.AlreadyFinished:
                TempData[ResultBannerKey] = "This send had already finished, so there was nothing left to stop.";
                TempData[ResultBannerKindKey] = "info";
                break;

            case SendStopResult.AlreadyStopped:
                TempData[ResultBannerKey] = "This send had already been stopped.";
                TempData[ResultBannerKindKey] = "info";
                break;

            default:
                var message = $"Sending stopped. {outcome.Stopped:N0} emails will not be sent.";
                if (outcome.InFlight > 0)
                {
                    message += $" {outcome.InFlight:N0} were already being handed to GOV.UK Notify and may still arrive.";
                }
                if (outcome.AlreadySent > 0)
                {
                    message += $" {outcome.AlreadySent:N0} had already been sent and cannot be recalled.";
                }
                TempData[ResultBannerKey] = message;
                TempData[ResultBannerKindKey] = "success";
                break;
        }

        return Redirect($"/admin/notifications/sends/{id}");
    }

    // Puts the send's failed emails back in the queue, for example after GOV.UK Notify was down or
    // its key was refused. Whoever may start or stop a send may retry it. The outbox asks Notify
    // for an earlier email before it sends one again, so nobody gets a second copy.
    [HttpPost("/admin/notifications/sends/{id:guid}/retry-failed")]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> RetryFailed(Guid id, CancellationToken ct)
    {
        Response.NoStore();

        var outcome = await outbox.RetryFailedAsync(id, AuditActor, ct);

        switch (outcome.Result)
        {
            case SendRetryResult.NotFound:
                return NotFound();

            case SendRetryResult.NothingToRetry:
                TempData[ResultBannerKey] = "This send has no failed emails to retry.";
                TempData[ResultBannerKindKey] = "info";
                break;

            case SendRetryResult.Stopped:
                TempData[ResultBannerKey] = "This send was stopped, so its failed emails cannot be sent again.";
                TempData[ResultBannerKindKey] = "info";
                break;

            default:
                TempData[ResultBannerKey] = $"{outcome.Retried:N0} failed emails are back in the queue.";
                TempData[ResultBannerKindKey] = "success";
                break;
        }

        return Redirect($"/admin/notifications/sends/{id}");
    }

    // Floored at 1, no upper clamp: an admin setting is trusted, the same convention every other
    // paged-rows setting in this codebase already follows.
    private async Task<int> ResolvePageSizeAsync()
    {
        var size = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        return size > 0 ? size : DefaultPageSize;
    }

    private static int ParsePage(string? value) =>
        int.TryParse(value, out var parsed) && parsed > 0 ? parsed : 1;

    // An unknown, garbled or empty value means no filter, so a stale or hand-edited link still
    // shows the whole history instead of an error.
    private static Guid? ParsePageFilter(string? value) =>
        Guid.TryParse(value, out var parsed) && parsed != Guid.Empty ? parsed : null;

    private static int TotalPages(int total, int pageSize) =>
        pageSize <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
}
