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

// Finding a subscriber by address or name, seeing everything the service holds about one, and the
// two acts that follow: turning their emails off or on, and erasing their data on request. The
// class key (Subscribers) gates search and view; the action key (SubscriberErase), ANDed on top of
// it, gates only the erase confirmation and its POST.
[RequireAdminSection(AdminNavKeys.Subscribers)]
public sealed class SubscriberAdminController(
    ISubscriberDirectory directory,
    ISuppressionService suppressions,
    ISubscriberErasureService erasure,
    ISettingService settings,
    IAdminAccessPolicy access,
    ICurrentUserService currentUser,
    IMailingListMembershipAdminService memberships,
    IPageFollowerAdminService followers) : Controller
{
    private const int DefaultPageSize = 20;
    private const string ResultBannerKey = "SubscriberAdminResult";

    [HttpGet("/admin/notifications/subscribers")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Index(
        [FromQuery(Name = "q")] string? q, [FromQuery] string? page, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var query = SubscriberSearchQuery.Parse(q, page);
        var pageSize = await ResolvePageSizeAsync();

        // A term that fails validation shows the error and no list. A blank term lists everyone.
        if (query.Error is not null)
        {
            return View(new SubscriberSearchViewModel { Query = query, PageSize = pageSize });
        }

        var results = await directory.SearchAsync(query.Term, query.Page, pageSize, cancellationToken);

        return View(new SubscriberSearchViewModel
        {
            Query = query, Rows = results.Rows, Total = results.Total, Page = results.Page, PageSize = pageSize
        });
    }

    private async Task<int> ResolvePageSizeAsync()
    {
        var size = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        return size > 0 ? size : DefaultPageSize;
    }

    [HttpGet("/admin/notifications/subscribers/{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Person(
        [FromRoute] Guid id, [FromQuery] int listsPage, [FromQuery] int pagesPage, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        // The mailing lists and the followed pages are two paged tables, each with its own page number.
        var paging = new SubscriberPersonPaging(listsPage, pagesPage, await ResolvePageSizeAsync());
        var person = await directory.GetPersonAsync(id, paging, cancellationToken);
        if (person is null) return NotFound();

        var canErase = await access.CanAccessAsync(User, AdminNavKeys.SubscriberErase);
        var canSeeLists = await access.CanAccessAsync(User, AdminNavKeys.MailingLists);
        var canSeeSends = await access.CanAccessAsync(User, AdminNavKeys.NotificationSends);
        var canSeeEmailLog = await access.CanAccessAsync(User, AdminNavKeys.EmailLog);
        var canSeePages = await access.CanAccessAsync(User, AdminNavKeys.ContentPages);
        var canManageFollows = await access.CanAccessAsync(User, AdminNavKeys.PageFollowers);

        return View(new SubscriberPersonViewModel
        {
            Id = id, Person = person, CanErase = canErase, CanSeeLists = canSeeLists,
            CanSeeSends = canSeeSends, CanSeePages = canSeePages, CanManageFollows = canManageFollows,
            CanSeeEmailLog = canSeeEmailLog
        });
    }

    // Removing a subscription acts on every row that shares the address, the same as the page does
    // when it reads them. The person page already shows the result, so there is no confirmation page.
    // Each removal also needs the grant of the section that owns it, as it does in that section.
    [HttpPost("/admin/notifications/subscribers/{id:guid}/lists/{listId:guid}/remove")]
    [RequireAdminSection(AdminNavKeys.MailingLists)]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> RemoveFromList(
        [FromRoute] Guid id, [FromRoute] Guid listId, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var person = await directory.GetPersonAsync(id, cancellationToken);
        if (person is null) return NotFound();

        var removed = await memberships.RemoveAsync(
            listId, person.Accounts.Select(a => a.Id).ToList(), currentUser.UserId, cancellationToken);

        TempData[ResultBannerKey] = removed > 0
            ? "Removed from the mailing list"
            : "This person was not on that mailing list";
        return RedirectToAction(nameof(Person), new { id });
    }

    [HttpPost("/admin/notifications/subscribers/{id:guid}/pages/{pageId:guid}/stop-following")]
    [RequireAdminSection(AdminNavKeys.PageFollowers)]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> StopFollowing(
        [FromRoute] Guid id, [FromRoute] Guid pageId, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var person = await directory.GetPersonAsync(id, cancellationToken);
        if (person is null) return NotFound();

        var removed = await followers.UnsubscribeAsync(
            pageId, person.Accounts.Select(a => a.Id).ToList(), currentUser.UserId, cancellationToken);

        TempData[ResultBannerKey] = removed > 0
            ? "Stopped following the page"
            : "This person was not following that page";
        return RedirectToAction(nameof(Person), new { id });
    }
    [HttpGet("/admin/notifications/subscribers/{id:guid}/turn-off")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmTurnOff([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var person = await directory.GetPersonAsync(id, cancellationToken);
        if (person is null) return NotFound();

        return View("TurnOff", new SubscriberSuppressionActionViewModel { Id = id, Email = person.Email });
    }

    [HttpPost("/admin/notifications/subscribers/{id:guid}/turn-off")]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> TurnOff(
        [FromRoute] Guid id, [FromForm] string? email, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var person = await directory.GetPersonAsync(id, cancellationToken);
        if (person is null) return NotFound();

        // Bound to the address the operator saw: a missing or different one is "review again".
        var outcome = SameAddress(person.Email, email)
            ? await suppressions.SuppressAsync(id, currentUser.UserId, email, cancellationToken)
            : SuppressOutcome.AddressChanged;
        if (outcome == SuppressOutcome.AddressChanged)
        {
            var current = await directory.GetPersonAsync(id, cancellationToken);
            if (current is null) return NotFound();
            return View("TurnOff", new SubscriberSuppressionActionViewModel
            {
                Id = id, Email = current.Email, ChangedNotice = AddressChangedNotice
            });
        }

        TempData[ResultBannerKey] = "Emails to this address have been turned off";
        return RedirectToAction(nameof(Person), new { id });
    }

    [HttpGet("/admin/notifications/subscribers/{id:guid}/turn-on")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmTurnOn([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var person = await directory.GetPersonAsync(id, cancellationToken);
        if (person is null) return NotFound();

        return View("TurnOn", new SubscriberSuppressionActionViewModel
        {
            Id = id, Email = person.Email, SuppressionReason = person.SuppressionReason,
            Blocked = person.Accounts.Any(a => a.Blocked)
        });
    }

    [HttpPost("/admin/notifications/subscribers/{id:guid}/turn-on")]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> TurnOn(
        [FromRoute] Guid id, [FromForm] string? email, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var shown = await directory.GetPersonAsync(id, cancellationToken);
        if (shown is null) return NotFound();

        // Bound to the address the operator saw: a missing or different one is "review again".
        var result = SameAddress(shown.Email, email)
            ? await suppressions.UnsuppressAsync(id, currentUser.UserId, email, cancellationToken)
            : new UnsuppressResult(UnsuppressOutcome.AddressChanged, shown.Email);

        if (result.Outcome == UnsuppressOutcome.AddressChanged)
        {
            return View("TurnOn", new SubscriberSuppressionActionViewModel
            {
                Id = id, Email = shown.Email, SuppressionReason = shown.SuppressionReason,
                Blocked = shown.Accounts.Any(a => a.Blocked), ChangedNotice = AddressChangedNotice
            });
        }

        if (result.Outcome == UnsuppressOutcome.RefusedBlocked)
        {
            // Re-show the confirmation page rather than acting: it already carries the explanation,
            // and the person asked never to be contacted, not for this click to be quietly ignored.
            var person = await directory.GetPersonAsync(id, cancellationToken);
            if (person is null) return NotFound();
            return View("TurnOn", new SubscriberSuppressionActionViewModel
            {
                Id = id, Email = person.Email, SuppressionReason = person.SuppressionReason, Blocked = true
            });
        }

        if (result.Outcome == UnsuppressOutcome.NothingToLift)
        {
            var stillThere = await directory.GetPersonAsync(id, cancellationToken);
            if (stillThere is null) return NotFound();
        }
        else
        {
            TempData[ResultBannerKey] = "Emails to this address have been turned back on";
        }

        return RedirectToAction(nameof(Person), new { id });
    }

    [HttpGet("/admin/notifications/subscribers/{id:guid}/erase")]
    [RequireAdminSection(AdminNavKeys.SubscriberErase)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmErase([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var preview = await erasure.PreviewAsync(id, cancellationToken);
        if (preview is null) return NotFound();

        return View("Erase", new SubscriberEraseViewModel
        {
            Id = id, Email = preview.Email, AccountCount = preview.AccountCount,
            ListCount = preview.ListCount, PageCount = preview.PageCount,
            SentEmailCount = preview.SentEmailCount
        });
    }

    [HttpPost("/admin/notifications/subscribers/{id:guid}/erase")]
    [RequireAdminSection(AdminNavKeys.SubscriberErase)]
    [ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Erase(
        [FromRoute] Guid id, [FromForm] string? choice, [FromForm] bool confirmed,
        [FromForm] string? email, CancellationToken cancellationToken)
    {
        // The page shows a subscriber's email address, so it must not stay in a shared cache.
        Response.NoStore();

        var preview = await erasure.PreviewAsync(id, cancellationToken);
        if (preview is null) return NotFound();

        // Bound to the address the operator saw: a missing or different one is "review again".
        if (!SameAddress(preview.Email, email))
        {
            return AddressChangedErase(id, preview);
        }

        var choiceError = choice is "forget" or "keep" ? null : "Select what should happen to the email address";
        var confirmError = confirmed ? null : "Confirm that you understand this cannot be undone";

        if (choiceError is not null || confirmError is not null)
        {
            return View("Erase", new SubscriberEraseViewModel
            {
                Id = id, Email = preview.Email, AccountCount = preview.AccountCount,
                ListCount = preview.ListCount, PageCount = preview.PageCount,
                SentEmailCount = preview.SentEmailCount, Choice = choice, Confirmed = confirmed,
                ChoiceError = choiceError, ConfirmError = confirmError
            });
        }

        var result = await erasure.EraseAsync(id, choice == "keep", currentUser.UserId, email, cancellationToken);
        if (result == ErasureResult.NotFound) return NotFound();
        if (result == ErasureResult.AddressChanged)
        {
            // Changed between the preview above and the lock: show what is there now.
            var current = await erasure.PreviewAsync(id, cancellationToken);
            return current is null ? NotFound() : AddressChangedErase(id, current);
        }

        TempData[ResultBannerKey] = "Data for that person has been erased";
        return Redirect("/admin/notifications/subscribers");
    }

    private const string AddressChangedNotice =
        "The email address for this person has changed since you opened this page. Nothing has been done. Check the address below and confirm again.";

    private static bool SameAddress(string shown, string? posted) =>
        !string.IsNullOrWhiteSpace(posted) && string.Equals(shown, posted, StringComparison.OrdinalIgnoreCase);

    private ViewResult AddressChangedErase(Guid id, ErasurePreview preview) =>
        View("Erase", new SubscriberEraseViewModel
        {
            Id = id, Email = preview.Email, AccountCount = preview.AccountCount,
            ListCount = preview.ListCount, PageCount = preview.PageCount,
            SentEmailCount = preview.SentEmailCount, ChangedNotice = AddressChangedNotice
        });
}
