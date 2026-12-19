using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Which pages have followers, who they are, and removing a follower. The class key (PageFollowers)
// gates the screens. Every action also carries the Subscribers key, because the lists show email
// addresses. The attribute allows one use for each target, so the second key sits on each action.
[RequireAdminSection(AdminNavKeys.PageFollowers)]
public sealed class PageFollowerAdminController(
    IPageFollowerAdminService followers,
    ISettingService settings,
    ICurrentUserService currentUser,
    INotificationSendHistory sendHistory,
    IAdminAccessPolicy access) : Controller
{
    public const string ResultBannerKey = "PageFollowerAdminResult";
    public const string ErrorKey = "PageFollowerAdminError";

    // The id of the field the error summary links to, when it is not the follower list.
    public const string ErrorFieldKey = "PageFollowerAdminErrorField";

    // What the user typed into the list name field, put back after an error.
    public const string ListNameAttemptKey = "PageFollowerAdminListNameAttempt";

    public const string ListNameFieldId = "page-list-name";
    public const string ListNameTooLongMessage = "List name must be 200 characters or fewer";

    public static string ListNameTakenMessage(string name) =>
        $"Another list is already called '{name}'. Enter a different name.";

    private const int DefaultPageSize = 20;
    private const int MaxFilterLength = 200;
    private const int RecentSendCount = 10;

    [HttpGet("/admin/notifications/pages")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Index(
        [FromQuery(Name = "q")] string? q, [FromQuery] int page = 1, CancellationToken cancellationToken = default)
    {
        // The page lists followers' email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var filter = CleanFilter(q);
        var pageSize = await ResolvePageSizeAsync();

        // The service keeps the page between 1 and the last page.
        var result = await followers.ListPagesAsync(filter, page, pageSize, cancellationToken);

        return View(new PageFollowerListViewModel
        {
            Filter = filter, Rows = result.Items, Total = result.Total, Page = result.Page, PageSize = result.PageSize
        });
    }

    [HttpGet("/admin/notifications/pages/{id:guid}")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Detail(
        [FromRoute] Guid id, [FromQuery(Name = "q")] string? q, [FromQuery] int page = 1,
        CancellationToken cancellationToken = default)
    {
        // The page lists followers' email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        var info = await followers.GetPageAsync(id, cancellationToken);
        if (info is null) return NotFound();

        var filter = CleanFilter(q);
        var pageSize = await ResolvePageSizeAsync();
        var result = await followers.GetFollowersAsync(id, filter, page, pageSize, cancellationToken);
        var listName = await followers.GetPageListNameAsync(id, cancellationToken);

        var canSeeSends = await access.CanAccessAsync(User, AdminNavKeys.NotificationSends);
        var sends = canSeeSends
            ? await sendHistory.ListAsync(1, RecentSendCount, id, cancellationToken)
            : new NotificationSendPage([], 0);

        var baseUrl = DetailUrl(id);
        return View(new PageFollowerDetailViewModel
        {
            Page = info, CanSeeSends = canSeeSends, RecentSends = sends.Sends, TotalSends = sends.Total,
            Followers = new PageFollowersPartialModel
            {
                PageId = id, Rows = result.Items, Total = result.Total, Page = result.Page,
                PageSize = result.PageSize, Filter = filter, BaseUrl = baseUrl,
                ReturnUrl = baseUrl + PageFollowerUrls.Query(filter, result.Page),
                ListName = listName, CanRenameList = !info.PageDeleted, CanOpenSubscribers = true,
                ListVersion = await followers.GetPageListVersionAsync(id, cancellationToken)
            }
        });
    }

    [HttpPost("/admin/notifications/pages/{id:guid}/unsubscribe")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Unsubscribe(
        [FromRoute] Guid id, [FromForm] Guid[]? subscriberIds, [FromForm] string? returnUrl,
        CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var info = await followers.GetPageAsync(id, cancellationToken);
        if (info is null) return NotFound();

        var back = LocalReturnUrl(returnUrl, id);

        var selected = (subscriberIds ?? []).Distinct().ToArray();
        if (selected.Length == 0)
        {
            TempData[ErrorKey] = "Select at least one person to unsubscribe";
            return LocalRedirect(back);
        }

        var removed = await followers.UnsubscribeAsync(id, selected, currentUser.UserId, cancellationToken);
        if (removed > 0)
        {
            TempData[ResultBannerKey] = removed == 1
                ? "1 person no longer follows this page"
                : $"{removed} people no longer follow this page";
        }
        else
        {
            TempData[ErrorKey] = "Those people were not following this page any more";
        }

        return LocalRedirect(back);
    }

    [HttpPost("/admin/notifications/pages/{id:guid}/list-name")]
    [RequireAdminSection(AdminNavKeys.Subscribers)]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ListName(
        [FromRoute] Guid id, [FromForm] string? listName, [FromForm] string? returnUrl,
        [FromForm] uint? listVersion, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        PageListNameResult result;
        try
        {
            result = await followers.SetPageListNameAsync(id, listName, currentUser.UserId, listVersion, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            TempData[ErrorKey] = ex.Message;
            return LocalRedirect(LocalReturnUrl(returnUrl, id));
        }
        if (result == PageListNameResult.PageNotFound) return NotFound();

        var wanted = listName?.Trim() ?? "";
        switch (result)
        {
            case PageListNameResult.Saved:
                TempData[ResultBannerKey] = $"List name changed to '{wanted}'";
                break;
            case PageListNameResult.Cleared:
                TempData[ResultBannerKey] = "The list uses its default name again";
                break;
            default:
                TempData[ErrorKey] = result == PageListNameResult.TooLong
                    ? ListNameTooLongMessage
                    : ListNameTakenMessage(wanted);
                TempData[ErrorFieldKey] = ListNameFieldId;
                // Keep the cookie small: the field allows 200 characters, so more is never useful.
                TempData[ListNameAttemptKey] = wanted.Length > 250 ? wanted[..250] : wanted;
                break;
        }

        return LocalRedirect(LocalReturnUrl(returnUrl, id));
    }

    // Only a local address is a safe place to send the user back to.
    private string LocalReturnUrl(string? returnUrl, Guid id) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : DetailUrl(id);

    private static string DetailUrl(Guid id) => $"/admin/notifications/pages/{id}";

    private static string? CleanFilter(string? q)
    {
        var trimmed = q?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length > MaxFilterLength ? trimmed[..MaxFilterLength] : trimmed;
    }

    private async Task<int> ResolvePageSizeAsync()
    {
        var size = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        return size > 0 ? size : DefaultPageSize;
    }
}
