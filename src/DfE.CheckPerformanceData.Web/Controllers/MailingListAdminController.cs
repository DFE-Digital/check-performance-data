using System.Text;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Mailing lists: create, rename, close, look at who is on them, and hand the membership off as a
// CSV. Gated by the mailing-lists grant; the download additionally needs mailing-list-export,
// because an export takes personal data out of the service.
[RequireAdminSection(AdminNavKeys.MailingLists)]
public sealed class MailingListAdminController(
    IMailingListAdminService lists,
    ISuppressionService suppressions,
    ISettingService settings,
    IAdminAccessPolicy access,
    ICurrentUserService currentUser) : Controller
{
    private const string ResultBannerKey = "MailingListsResult";
    private const int DefaultPageSize = 20;

    public const string KeyImmutableMessage =
        "The key cannot be changed. Sign-up buttons on pages and files already exported refer to " +
        "this list by its key. Change the name instead.";

    public const string KeyReservedMessage = "'new' cannot be used as a key. Choose a different key.";
    public const string KeyEmptyMessage = "Enter a key using letters and numbers, for example ks4-updates";
    public const string KeyTooLongMessage = "Key must be 100 characters or fewer";

    public static string NameTakenMessage(string name) =>
        $"Another list is already called '{name}'. Enter a different name.";

    public static string KeyTakenMessage(string key) =>
        $"A list with the key '{key}' already exists. Keys cannot be reused, even by a closed list.";

    [HttpGet("/admin/notifications/lists")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(string? q, bool closed, int page, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var query = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var pageSize = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        var result = await lists.GetIndexAsync(query, closed, page, pageSize, cancellationToken);

        var suppressedCount = await suppressions.CountAsync(cancellationToken);
        return View(new MailingListIndexViewModel
        {
            Lists = result.Lists,
            SuppressedCount = suppressedCount,
            AllListsCount = result.Unfiltered,
            Query = query,
            ShowClosed = closed
        });
    }

    [HttpGet("/admin/notifications/lists/new")]
    [RequiresNoStore]
    public IActionResult New()
    {
        Response.NoStore();
        return View("Edit", new MailingListFormViewModel { IsNew = true });
    }

    [HttpPost("/admin/notifications/lists/new")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Create(MailingListFormViewModel form, CancellationToken cancellationToken)
    {
        Response.NoStore();

        form.IsNew = true;
        ValidateKeyForCreate(form);
        ValidateNameAndDescription(form);
        if (ModelState.IsValid) await ValidateNameIsFreeAsync(form, null, cancellationToken);

        if (!ModelState.IsValid)
        {
            return View("Edit", form);
        }

        var normalisedKey = MailingListKey.Normalise(form.Key);
        var id = await lists.CreateAsync(
            normalisedKey, form.Name!.Trim(), form.Description, currentUser.UserId,
            form.NameCollection, cancellationToken);
        if (id is null)
        {
            // The service refuses a taken key or a taken name. Ask again to show the right error.
            await ValidateNameIsFreeAsync(form, null, cancellationToken);
            if (ModelState.IsValid) ModelState.AddModelError(nameof(form.Key), KeyTakenMessage(normalisedKey));
            return View("Edit", form);
        }

        TempData[ResultBannerKey] = $"Mailing list '{form.Name}' created.";
        return Redirect($"/admin/notifications/lists/{normalisedKey}");
    }

    [HttpGet("/admin/notifications/lists/{key}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Detail(
        [FromRoute] string key, [FromQuery] MailingListFilterQuery query, CancellationToken cancellationToken)
    {
        // The page lists members' names and email addresses, so it must not stay in a shared cache.
        Response.NoStore();

        ViewData["AdminWide"] = true;

        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        var canExport = await access.CanAccessAsync(User, AdminNavKeys.MailingListExport);
        var canOpenSubscribers = await access.CanAccessAsync(User, AdminNavKeys.Subscribers);
        var exportUrl = $"/admin/notifications/lists/{summary.Key}/export.csv{query.ToQueryString()}";
        var pageSize = await ResolvePageSizeAsync();

        // Fetched before parsing so an admin correcting one bad field still sees every select
        // populated, rather than everything but the field they are fixing collapsing to "Any".
        var filterOptions = await lists.GetFilterOptionsAsync(summary.Id, cancellationToken);

        if (!query.TryParse(out var filter, out var errors))
        {
            return View(new MailingListDetailViewModel
            {
                Summary = summary, Query = query, Errors = errors,
                Total = 0, Page = query.PageNumber, PageSize = pageSize,
                CanExport = canExport, CanOpenSubscribers = canOpenSubscribers, ExportUrl = exportUrl, FilterOptions = filterOptions
            });
        }

        var pageNumber = query.PageNumber;
        var membersPage = await lists.GetMembersPageAsync(summary.Id, filter, pageNumber, pageSize, cancellationToken);

        // A stale `?page=` on a filter that has since narrowed lands past the end — show the last
        // real page rather than an empty one.
        if (membersPage.Members.Count == 0 && pageNumber > 1 && membersPage.Total > 0)
        {
            pageNumber = Math.Max(1, (int)Math.Ceiling(membersPage.Total / (double)pageSize));
            membersPage = await lists.GetMembersPageAsync(summary.Id, filter, pageNumber, pageSize, cancellationToken);
        }

        return View(new MailingListDetailViewModel
        {
            Summary = summary, Query = query, Errors = [],
            Members = membersPage.Members, Total = membersPage.Total,
            Page = pageNumber, PageSize = pageSize,
            CanExport = canExport, CanOpenSubscribers = canOpenSubscribers, ExportUrl = exportUrl, FilterOptions = filterOptions
        });
    }

    // The list changed after the page loaded: nothing was saved, so show the list as it is now.
    private RedirectResult ConflictRedirect(string key, ConcurrencyConflictException ex)
    {
        TempData[ResultBannerKey] = ex.Message;
        return Redirect($"/admin/notifications/lists/{key}");
    }

    [HttpGet("/admin/notifications/lists/{key}/edit")]
    [RequiresNoStore]
    public async Task<IActionResult> Edit([FromRoute] string key, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        return View(new MailingListFormViewModel
        {
            IsNew = false, Key = summary.Key, Name = summary.Name, Description = summary.Description,
            NameCollection = summary.NameCollection,
            Version = summary.Version
        });
    }

    [HttpPost("/admin/notifications/lists/{key}/edit")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Update([FromRoute] string key, MailingListFormViewModel form, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        form.IsNew = false;

        // A posted key that normalises to something other than the list's own key is refused,
        // naming the reason, and nothing is saved.
        if (!string.IsNullOrWhiteSpace(form.Key) &&
            !string.Equals(MailingListKey.Normalise(form.Key), summary.Key, StringComparison.Ordinal))
        {
            ModelState.AddModelError(nameof(form.Key), KeyImmutableMessage);
        }

        ValidateNameAndDescription(form);

        // An unchanged name is kept, even when another list already shares it.
        if (ModelState.IsValid && ListNames.Normalise(form.Name!) != ListNames.Normalise(summary.Name))
        {
            await ValidateNameIsFreeAsync(form, summary.Id, cancellationToken);
        }

        if (!ModelState.IsValid)
        {
            form.Key = summary.Key;
            return View("Edit", form);
        }

        MailingListUpdateResult saved;
        try
        {
            saved = await lists.UpdateAsync(
                summary.Id, form.Name!.Trim(), form.Description, currentUser.UserId,
                form.NameCollection, form.Version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            TempData[ResultBannerKey] = ex.Message;
            return Redirect($"/admin/notifications/lists/{summary.Key}");
        }
        if (saved == MailingListUpdateResult.Invalid)
        {
            ValidateNameAndDescription(form);
            form.Key = summary.Key;
            return View("Edit", form);
        }

        if (saved == MailingListUpdateResult.NameTaken)
        {
            ModelState.AddModelError(nameof(form.Name), NameTakenMessage(form.Name.Trim()));
            form.Key = summary.Key;
            return View("Edit", form);
        }
        TempData[ResultBannerKey] = "Changes saved.";
        return Redirect($"/admin/notifications/lists/{summary.Key}");
    }

    [HttpGet("/admin/notifications/lists/{key}/close")]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmClose([FromRoute] string key, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();
        if (!summary.IsActive) return Redirect($"/admin/notifications/lists/{summary.Key}");

        // The view file is Close.cshtml — MVC's convention would otherwise look for
        // ConfirmClose.cshtml, which does not exist, and 500 with "view not found".
        return View("Close", new MailingListCloseViewModel
        {
            Key = summary.Key, Name = summary.Name, TotalMembers = summary.TotalMembers, Version = summary.Version
        });
    }

    [HttpPost("/admin/notifications/lists/{key}/close")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Close([FromRoute] string key, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        try
        {
            await lists.SetActiveAsync(summary.Id, isActive: false, currentUser.UserId, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(summary.Key, ex);
        }
        TempData[ResultBannerKey] = $"'{summary.Name}' is closed. Nobody new can join it.";
        return Redirect($"/admin/notifications/lists/{summary.Key}");
    }

    [HttpPost("/admin/notifications/lists/{key}/reopen")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Reopen([FromRoute] string key, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        try
        {
            await lists.SetActiveAsync(summary.Id, isActive: true, currentUser.UserId, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(summary.Key, ex);
        }
        TempData[ResultBannerKey] = $"'{summary.Name}' is open again.";
        return Redirect($"/admin/notifications/lists/{summary.Key}");
    }

    [HttpGet("/admin/notifications/lists/{key}/delete")]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmDelete([FromRoute] string key, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        // The view file is Delete.cshtml; the explicit name stops MVC looking for ConfirmDelete.cshtml.
        return View("Delete", new MailingListDeleteViewModel
        {
            Key = summary.Key, Name = summary.Name, TotalMembers = summary.TotalMembers, Version = summary.Version
        });
    }

    [HttpPost("/admin/notifications/lists/{key}/delete")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Delete(
        [FromRoute] string key, int? seenMembers, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        // The admin decided on the count the confirmation page showed. If people joined or left
        // since then, show the new count and delete nothing.
        if (seenMembers != summary.TotalMembers)
        {
            return View("Delete", new MailingListDeleteViewModel
            {
                Key = summary.Key, Name = summary.Name, TotalMembers = summary.TotalMembers, CountChanged = true,
                Version = summary.Version
            });
        }

        try
        {
            await lists.DeleteAsync(summary.Id, currentUser.UserId, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(summary.Key, ex);
        }
        TempData[ResultBannerKey] = $"'{summary.Name}' has been deleted.";
        return Redirect("/admin/notifications/lists");
    }

    [HttpGet("/admin/notifications/lists/{key}/export.csv")]
    [RequireAdminSection(AdminNavKeys.MailingListExport)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequiresNoStore]
    public async Task<IActionResult> Export(
        [FromRoute] string key, [FromQuery] MailingListFilterQuery query, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var summary = await lists.GetByKeyAsync(key, cancellationToken);
        if (summary is null) return NotFound();

        if (!query.TryParse(out var filter, out _))
        {
            // No audit, no file: an export can never leave carrying a filter the admin never
            // actually applied.
            return Redirect($"/admin/notifications/lists/{summary.Key}{query.ToQueryString()}");
        }

        // Counted and written to the audit trail before a single byte streams — see
        // IMailingListAdminService.RecordExportAsync.
        await lists.RecordExportAsync(summary.Id, filter, currentUser.UserId, cancellationToken);

        var fileName = lists.ExportFileName(summary.Key);
        return new StreamedCsvResult(lists.StreamMembersAsync(summary.Id, filter, cancellationToken), fileName);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private void ValidateKeyForCreate(MailingListFormViewModel form)
    {
        var normalised = MailingListKey.Normalise(form.Key);
        if (normalised.Length == 0)
        {
            ModelState.AddModelError(nameof(form.Key), KeyEmptyMessage);
        }
        else if (MailingListKey.IsReserved(normalised))
        {
            ModelState.AddModelError(nameof(form.Key), KeyReservedMessage);
        }
        else if (normalised.Length > MailingListKey.MaxLength)
        {
            ModelState.AddModelError(nameof(form.Key), KeyTooLongMessage);
        }
    }

    // The service owns the name and description rules; the form shows what it reports.
    private void ValidateNameAndDescription(MailingListFormViewModel form)
    {
        foreach (var error in lists.ValidateDetails(form.Name, form.Description))
        {
            ModelState.AddModelError(
                error.Field == MailingListDetailsRules.NameField ? nameof(form.Name) : nameof(form.Description),
                error.Message);
        }
    }

    // No two lists share a name, page follower lists included. The service checks again on save.
    private async Task ValidateNameIsFreeAsync(
        MailingListFormViewModel form, Guid? listId, CancellationToken cancellationToken)
    {
        var name = form.Name!.Trim();
        if (await lists.IsNameTakenAsync(name, listId, cancellationToken))
        {
            ModelState.AddModelError(nameof(form.Name), NameTakenMessage(name));
        }
    }

    // Reads CMS:PageLength. The admin setting is trusted verbatim (floor only, no upper clamp) —
    // the same convention as AppLogsController and SearchAnalyticsController.
    private async Task<int> ResolvePageSizeAsync()
    {
        var size = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        return size > 0 ? size : DefaultPageSize;
    }

    // Streams the query results straight to the response body as CSV — no intermediate string
    // buffer, so an unbounded list stays well under the working set.
    private sealed class StreamedCsvResult(IAsyncEnumerable<MailingListMember> members, string fileName) : IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            var response = context.HttpContext.Response;
            response.ContentType = "text/csv; charset=utf-8";
            response.Headers.Append("Content-Disposition", $"attachment; filename=\"{fileName}\"");

            // The action has already set no-store. The result sets it again, so the result is safe
            // wherever it is returned from. The shared helper assigns the value and does not append
            // it, so the header holds one value.
            response.NoStore();

            // leaveOpen: true keeps the response body open for downstream middleware — the dev
            // diagnostic footer middleware wraps every response in a MemoryStream and reads it
            // back after the pipeline unwinds, which fails with "Cannot access a closed Stream"
            // when a StreamWriter disposes the body by default.
            await using var writer = new StreamWriter(
                response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), bufferSize: 4096, leaveOpen: true);
            await MailingListCsv.WriteAsync(writer, members, context.HttpContext.RequestAborted);
        }
    }
}
