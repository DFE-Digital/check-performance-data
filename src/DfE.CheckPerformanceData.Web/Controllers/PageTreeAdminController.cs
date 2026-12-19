using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.ContentStaging;
using DfE.CheckPerformanceData.Application.Search;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Guidance;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Models.PageTree;
using DfE.CheckPerformanceData.Web.PageTree;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The CMS page-tree admin surface: browse / create / edit / rename / move / copy / delete /
// publish page nodes and edit their content. Gated by the content-pages section grant, with
// the sample-seed action requiring the separate seed-sample-pages grant.
[RequireAdminSection(AdminNavKeys.ContentPages)]
public sealed class PageTreeAdminController(
    IPageNodeService pageNodeService,
    PageNodePathValidator pathValidator,
    IHtmlRenderingService htmlRenderingService,
    IPageNodeContentEditor nodeContentEditor,
    ISettingService settingService,
    IPagePublishNotifier publishNotifier,
    IAdminAccessPolicy adminAccess,
    ICurrentUserService currentUser,
    SamplePageNodeSeeder samplePageSeeder,
    ManifestContentImporter contentImporter,
    IHostEnvironment hostEnvironment,
    INotifyRuntime notifyRuntime,
    IPageFollowerAdminService pageFollowers,
    ISubscriptionReader subscriptions) : Controller
{
    /// <summary>The TempData key for the "send me a copy" result. Only the confirm page reads it.
    /// Public pages read the subscriber banner key, so the editor's address must not go there.</summary>
    public const string PreviewCopyBannerKey = "PublishNotifyPreviewResult";

    private const int DefaultPageLength = 20;
    private const int MaxFollowerFilterLength = 200;

    // The Subscribers tab keeps its own query names so they never clash with another part of the editor.
    private const string SubscribersFilterParam = "fq";
    private const string SubscribersPageParam = "fpage";

    [HttpGet("/admin/pages")]
    [HttpGet("/admin/pages/{id:guid}")]
    public async Task<IActionResult> Index(Guid? id, string? q, int page = 1)
    {
        // Resolve the selected node (null = root).
        PageNodeDto? selected = null;
        if (id.HasValue)
        {
            selected = await pageNodeService.GetNodeByIdAsync(id.Value);
            if (selected is null) return NotFound();
        }

        // Direct children of the selected node, ordered by SortOrder.
        var allItems = await pageNodeService.GetTreeAsync();
        IEnumerable<PageNodeTreeItemDto> children = allItems
            .Where(n => n.ParentId == id)
            .OrderBy(n => n.SortOrder);

        // Optional search filter on Title or Segment (case-insensitive).
        var trimmedQ = q?.Trim();
        if (!string.IsNullOrEmpty(trimmedQ))
        {
            children = children.Where(n =>
                n.Title.Contains(trimmedQ, StringComparison.OrdinalIgnoreCase) ||
                n.Segment.Contains(trimmedQ, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = children.ToList();
        var totalCount = filtered.Count;

        // Paging.
        var rawSize = await settingService.GetIntAsync(SettingKeys.CmsPageLength);
        var pageSize = rawSize > 0 ? rawSize : DefaultPageLength;
        var safePage = page < 1 ? 1 : page;
        var totalPages = totalCount == 0 ? 1 : (int)Math.Ceiling((double)totalCount / pageSize);

        var pageItems = filtered
            .Skip((safePage - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        // One grouped query for the rows on this page, not one per row.
        var followerCounts = await subscriptions.CountPageFollowersAsync(
            pageItems.Select(n => n.Id).ToList(), HttpContext.RequestAborted);

        var pageRows = pageItems
            .Select(n => new PageTreeGridRowViewModel
            {
                Id             = n.Id,
                Title          = n.Title,
                Segment        = n.Segment,
                Path           = n.Path,
                PageType       = n.PageType,
                HasLiveVersion = n.HasLiveVersion,
                FollowerCount  = followerCounts.GetValueOrDefault(n.Id)
            })
            .ToList();

        var selectedItem = id.HasValue
            ? allItems.FirstOrDefault(n => n.Id == id.Value)
            : null;

        var breadcrumb = BuildBreadcrumb(allItems, selected?.ParentId);

        var vm = new PageTreeGridViewModel
        {
            SelectedId             = id,
            SelectedTitle          = selected?.Title ?? "All pages",
            SelectedPath           = selected?.Path,
            SelectedPageType       = selected?.PageType,
            SelectedParentId       = selected?.ParentId,
            SelectedHasLiveVersion = selectedItem?.HasLiveVersion ?? false,
            Children               = pageRows,
            SearchQuery            = trimmedQ,
            CurrentPage            = safePage,
            TotalPages             = totalPages,
            TotalCount             = totalCount,
            PageSize               = pageSize,
            Breadcrumb             = breadcrumb
        };

        return View(vm);
    }

    [HttpGet("/admin/pages/new")]
    public async Task<IActionResult> New(Guid? parentId)
    {
        string? parentTitle = null;
        if (parentId.HasValue)
        {
            var parent = await pageNodeService.GetNodeByIdAsync(parentId.Value);
            if (parent is null) return NotFound();
            parentTitle = parent.Title;
        }

        return View(new NewPageViewModel { ParentId = parentId, ParentTitle = parentTitle });
    }

    [HttpPost("/admin/pages/create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Guid? parentId, string? pageType, string? segment, string? title)
    {
        pageType ??= string.Empty;
        segment = PageSegment.Normalise(segment);
        title ??= string.Empty;

        if (pageType is not ("content" or "wiki" or "folder"))
            return await FormWithError(parentId, pageType, segment, title,
                "Page type must be content, wiki, or folder.");

        PageNodeDto? parent = null;
        if (parentId.HasValue)
        {
            parent = await pageNodeService.GetNodeByIdAsync(parentId.Value);
            if (parent is null) return NotFound();
        }

        var path = parent is null ? segment : parent.Path + "/" + segment;

        var (ok, error) = pathValidator.Validate(path);
        if (!ok)
            return View("New", BuildViewModel(parentId, parent?.Title, pageType, segment, title, error));

        if (await pageNodeService.GetNodeByPathAsync(path) is not null)
            return View("New", BuildViewModel(parentId, parent?.Title, pageType, segment, title,
                "A page already exists at that path."));

        var node = await pageNodeService.CreatePageAsync(
            parentId, segment, title, pageType, User?.Identity?.Name);

        return pageType is "content" or "wiki"
            ? Redirect($"/admin/pages/{node.Id}/edit")
            : Redirect("/admin/pages");
    }

    // ── Version preview ────────────────────────────────────────────────────────

    [HttpGet("/admin/pages/{id:guid}/versions/{versionId:int}/preview")]
    public async Task<IActionResult> VersionPreview(Guid id, int versionId)
    {
        var node = await pageNodeService.GetNodeByIdAsync(id);
        if (node is null) return NotFound();
        var version = (await pageNodeService.GetVersionsAsync(id)).FirstOrDefault(v => v.VersionId == versionId);
        if (version is null) return NotFound();

        if (node.PageType == "content")
        {
            var tree = ContentPageJson.Deserialize(version.Content) ?? [];
            return View("~/Views/Page/Content.cshtml", new RenderedPageViewModel
            {
                Title = node.Title, PageType = "content", Content = tree,
                Nav = ContentNavBuilder.Build(tree), IsPreview = true,
                // The page version shows the image versions recorded when it was saved.
                MediaPageVersionId = version.Id
            });
        }
        if (node.PageType == "wiki")
        {
            var all = await pageNodeService.GetTreeAsync() ?? [];
            var siblings = all.Where(n => n.ParentId == node.ParentId).OrderBy(n => n.SortOrder)
                .Select(n => new ContentNavItem(n.Title, "/" + n.Path, [])).ToList();
            return View("~/Views/Page/Wiki.cshtml", new RenderedPageViewModel
            {
                Title = node.Title, PageType = "wiki", WikiHtml = version.Content, Nav = siblings, IsPreview = true,
                MediaPageVersionId = version.Id
            });
        }
        return NotFound();
    }

    // ── Publish ───────────────────────────────────────────────────────────────

    [HttpPost("/admin/pages/{id:guid}/publish")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Publish(Guid id, int versionId, string? from, string? to)
    {
        // datetime-local fields post an unzoned wall-clock value (e.g. "2027-01-01T09:00") that the
        // editor typed in UK time. It is converted to UTC here because the scheduling code compares
        // against the UTC clock and the column is timestamptz, which requires UTC kind.
        var fromOk = PublishWindowTime.TryParse(from, "Publish from", out var fromUtc, out var fromError);
        var toOk = PublishWindowTime.TryParse(to, "Publish to", out var toUtc, out var toError);
        if (!fromOk || !toOk)
        {
            new PublishWindowError(versionId, from, to, fromError, toError).Save(TempData);
            return Redirect($"/admin/pages/{id}/edit#versions");
        }

        await pageNodeService.PublishAsync(id, versionId, fromUtc, toUtc, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit#versions");
    }

    // ── Publish and notify ────────────────────────────────────────────────────
    //
    // A separate action from PublishDraft above, and deliberately so: publishing never notifies
    // implicitly. An editor fixing a typo must not have to remember to opt out of emailing four
    // thousand schools.
    //
    // The confirmation is an interstitial page rather than this project's <govuk-confirm-modal>.
    // That component's own rationale rests on bulk operations being common and on keeping context
    // beside the row, and both invert here — this is a rare, irreversible, outbound action where
    // interrupting is the entire point. It also needs a page's worth of content (the count again,
    // the page, the subject, the rendered body, a send-me-a-copy control) against the modal's
    // contract of one warning sentence, and confirm-modal.js is a hard JavaScript dependency with
    // no fallback, which is a fair trade for deleting a page and not for a send to a thousand
    // inboxes.

    [HttpGet("/admin/pages/{id:guid}/publish-and-notify")]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    [RequiresNoStore]
    public async Task<IActionResult> ConfirmPublishAndNotify(Guid id, CancellationToken cancellationToken)
    {
        // The page shows the editor's own address and the live recipient figures.
        Response.NoStore();

        var preview = await publishNotifier.PreviewAsync(id, cancellationToken);
        if (preview is null) return NotFound();

        var notifyState = await notifyRuntime.GetStateAsync(cancellationToken);
        var canManageNotifySettings = User is not null
            && await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationSettings);
        return View("~/Views/PageTreeAdmin/PublishAndNotify.cshtml", new PublishAndNotifyViewModel
        {
            Preview = preview,
            YourEmail = currentUser.Email,
            // A direct GET on a page no rule covers explains itself immediately rather than
            // showing a confirm button that can only ever fail.
            Failure = preview.RuleKey is null ? PublishAndNotifyResult.NoRule : null,
            SendingHeld = notifyState.Outbox == OutboxBehaviour.Hold,
            CanManageNotifySettings = canManageNotifySettings
        });
    }

    [HttpPost("/admin/pages/{id:guid}/publish-and-notify")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    [RequiresNoStore]
    public async Task<IActionResult> PublishAndNotify(
        Guid id, int approvedCount, string? approvedRuleKey, Guid? approvedTemplateVersionId,
        int? approvedTargetVersion, int? approvedTargetMinorVersion, bool overrideCeiling,
        CancellationToken cancellationToken)
    {
        // A refusal re-renders the interstitial with the editor's address and the live figures.
        Response.NoStore();

        var user = User;
        var outcome = await publishNotifier.PublishAndNotifyAsync(
            id,
            new PublishAndNotifyApproval(
                approvedCount, approvedRuleKey, approvedTemplateVersionId, approvedTargetVersion, overrideCeiling,
                approvedTargetMinorVersion, ApprovedBy: currentUser.UserId),
            user?.Identity?.Name, cancellationToken);
        var result = outcome.Result;

        if (result is PublishAndNotifyResult.NoSuchPage) return NotFound();

        if (result is PublishAndNotifyResult.AlreadyAnnounced)
        {
            // Usually a double click: the first request published the page and queued the emails.
            // The editor goes to the same place as after a success, and learns that nobody got a
            // second email.
            TempData["PublishNotifyResult"] =
                "This version of the page is already published and announced. Nothing was sent again.";
            TempData["PublishNotifyShowHistory"] = user is not null
                && await adminAccess.CanAccessAsync(user, AdminNavKeys.NotificationSends);
            return Redirect($"/admin/pages/{id}/edit");
        }

        if (result is PublishAndNotifyResult.PublishedNobodyToNotify)
        {
            // The page went live, but nobody follows it now, so nothing was queued.
            TempData["PublishNotifyResult"] = "Page published. Nobody follows this page now, so no email was sent.";
            return Redirect($"/admin/pages/{id}/edit");
        }

        if (result is not PublishAndNotifyResult.Published)
        {
            // Nothing published and nothing queued. Re-render with the live figures so the editor
            // is deciding against what is true now rather than what was true when the page loaded.
            var preview = await publishNotifier.PreviewAsync(id, cancellationToken);
            if (preview is null) return NotFound();

            var notifyState = await notifyRuntime.GetStateAsync(cancellationToken);
            var canManageNotifySettings = user is not null
                && await adminAccess.CanAccessAsync(user, AdminNavKeys.NotificationSettings);
            return View("~/Views/PageTreeAdmin/PublishAndNotify.cshtml", new PublishAndNotifyViewModel
            {
                Preview = preview,
                YourEmail = currentUser.Email,
                Failure = result,
                SendingHeld = notifyState.Outbox == OutboxBehaviour.Hold,
                CanManageNotifySettings = canManageNotifySettings
            });
        }

        // The editor's own banner, not the subscriber-facing "NotificationBanner" key: that one is
        // read by the /notifications preferences page, and a page never redirects there, so
        // writing to it here only ever leaked the message forward to whoever read that key next.
        // The count is the people who follow the page. Some of them get the change in a summary.
        // While sending is off the emails stay in the outbox, so the banner says they wait.
        var held = (await notifyRuntime.GetStateAsync(cancellationToken)).Outbox == OutboxBehaviour.Hold;
        TempData["PublishNotifyResult"] =
            $"Page published. {PreviewCount(outcome.QueuedCount)} {(outcome.QueuedCount == 1 ? "follows" : "follow")} this page. " +
            (held
                ? "Email sending is turned off, so their emails will wait until it is turned back on."
                : "Each gets an email now or in their next summary email.");
        TempData["PublishNotifyShowHistory"] = user is not null
            && await adminAccess.CanAccessAsync(user, AdminNavKeys.NotificationSends);
        return Redirect($"/admin/pages/{id}/edit");

        static string PreviewCount(int count) =>
            count == 1 ? "1 person" : $"{count:N0} people";
    }

    [HttpPost("/admin/pages/{id:guid}/publish-and-notify/preview")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationSend)]
    public async Task<IActionResult> SendMeACopy(Guid id, CancellationToken cancellationToken)
    {
        // Publishes nothing and queues nothing: exactly one email, to the person about to authorise
        // the real one. The cheapest possible moment to notice a broken template.
        var result = await publishNotifier.SendMeACopyAsync(
            id, currentUser.Email, new TemplateTestSender(currentUser.UserId, null, currentUser.Email).SentBy,
            currentUser.UserId, cancellationToken);

        TempData[PreviewCopyBannerKey] = result switch
        {
            PreviewCopyResult.Sent => $"A preview has been sent to {currentUser.Email}. Nothing has been published.",
            PreviewCopyResult.Mocked =>
                "The preview was not sent. GOV.UK Notify is not sending emails, so it was written to the application log instead. Nothing has been published.",
            PreviewCopyResult.Suppressed =>
                $"The preview was not sent. {currentUser.Email} is blocked because earlier emails to it bounced or an administrator blocked it. Nothing has been published.",
            PreviewCopyResult.RateLimited =>
                "The preview was not sent. You have used your allowance of test emails for now. Try again later. Nothing has been published.",
            _ => "The preview could not be sent. Nothing has been published."
        };

        return RedirectToAction(nameof(ConfirmPublishAndNotify), new { id });
    }

    // ── Publish draft / Unpublish ─────────────────────────────────────────────

    [HttpPost("/admin/pages/{id:guid}/publish-draft")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PublishDraft(Guid id)
    {
        await pageNodeService.PublishDraftAsync(id, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    [HttpPost("/admin/pages/{id:guid}/unpublish")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unpublish(Guid id)
    {
        await pageNodeService.UnpublishAsync(id, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    // ── Save and publish (wiki editor) ────────────────────────────────────────

    [HttpPost("/admin/pages/{id:guid}/save-and-publish")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAndPublish(Guid id, string content)
    {
        content ??= string.Empty; // Content column is NOT NULL; a missing form value must not reach the DB as null.
        var rendered = htmlRenderingService.RenderHtml(content) ?? string.Empty;
        var plain = htmlRenderingService.StripTagsToPlainText(rendered);
        await pageNodeService.SaveWorkingContentAsync(id, content, plain, User?.Identity?.Name);
        await pageNodeService.PublishDraftAsync(id, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    // ── Content page Save (idempotent draft persist) ───────────────────────────

    [HttpPost("/admin/pages/{id:guid}/content/save-draft")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentSaveDraft(Guid id)
    {
        // Only a content page holds a widget tree. Refuse an unknown node and any other page type.
        if (await pageNodeService.GetNodeByIdAsync(id) is not { PageType: "content" }) return NotFound();

        // Goes through the content editor rather than straight to the service: the editor derives
        // the plain-text search body from the widget tree. Saving the JSON directly wrote an empty
        // body, which blanked the page's FTS SearchVector until the next widget mutation.
        await nodeContentEditor.SaveDraftAsync(id, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    // ── Version-level publish-now / unpublish ─────────────────────────────────

    // "Publish" makes the chosen version live NOW, open-ended. It deliberately ignores the row's
    // From/To fields — those are pre-filled with the version's current window and belong to "Save"
    // (which edits/schedules dates). Otherwise publishing an already-scheduled or past version would
    // just re-apply its old From date and never actually go live.
    [HttpPost("/admin/pages/{id:guid}/versions/publish-now")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PublishNow(Guid id, int versionId)
    {
        await pageNodeService.PublishAsync(id, versionId, DateTime.UtcNow, null, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit#versions");
    }

    [HttpPost("/admin/pages/{id:guid}/versions/unpublish")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnpublishVersion(Guid id, int versionId)
    {
        await pageNodeService.PublishAsync(id, versionId, null, null, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit#versions");
    }

    // ── Edit / Save ───────────────────────────────────────────────────────────

    [HttpGet("/admin/pages/{id:guid}/edit")]
    public async Task<IActionResult> Edit(
        Guid id, [FromQuery(Name = SubscribersFilterParam)] string? fq = null,
        [FromQuery(Name = SubscribersPageParam)] int fpage = 1)
    {
        var node = await pageNodeService.GetNodeByIdAsync(id);
        if (node is null) return NotFound();

        return node.PageType switch
        {
            "wiki"    => await WikiEditViewAsync(id, node),
            "content" => await ContentEditViewAsync(id, node, fq, fpage),
            _         => Redirect("/admin/pages")
        };
    }

    [HttpPost("/admin/pages/{id:guid}/save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(Guid id, string content)
    {
        content ??= string.Empty; // Content column is NOT NULL; a missing form value must not reach the DB as null.
        var rendered = htmlRenderingService.RenderHtml(content) ?? string.Empty;
        var plain = htmlRenderingService.StripTagsToPlainText(rendered);
        await pageNodeService.SaveWorkingContentAsync(id, content, plain, User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    // ── Seed sample pages ─────────────────────────────────────────────────────

    // Adds a small set of published sample pages under each of the four root nodes
    // (/wiki, /help, /support, /guidance). Idempotent: only pages whose (root, segment)
    // path does not already exist are created.
    //
    // Outside Production it also refreshes the fixture content the automated browser tests
    // navigate to, under its own /development-testing root. Two seeds behind one button because
    // they answer the same question — "give me something to look at" — and a developer who wants
    // real pages to work against wants both. They stay separate underneath because their rules
    // differ: sample content is left alone where it already exists, fixture content is replaced.
    //
    // The fixtures are a file in Data/Import. Start-up imports it into the environments the
    // manifest names; the button imports the same file wherever it is pressed.
    [HttpPost("/admin/pages/sample-seed")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.SeedSamplePages)]
    public async Task<IActionResult> SampleSeed()
    {
        var created = await samplePageSeeder.SeedAsync();
        var message = created switch
        {
            0 => "Sample pages are already present. Nothing was added.",
            1 => "Added 1 sample page.",
            _ => $"Added {created} sample pages."
        };

        if (FixtureSeedingAllowed)
        {
            // Created or replaced: a run that repaired three emptied fixtures created nothing
            // and did all of the work.
            var imported = await contentImporter.ImportFileAsync(
                ManifestContentImporter.FolderIn(hostEnvironment.ContentRootPath), TestFixtureSeedBundle.FileName);
            if (imported.PageNodesCreated + imported.PageNodesUpdated > 0)
                message += $" Refreshed the test fixture pages under /{DefaultPageNodeRoots.DevelopmentTestingSegment}.";
        }

        TempData["SampleSeedResult"] = message;
        return Redirect("/admin/pages");
    }

    // Fixture content is scaffolding for the automated tests, and Production is the one environment
    // where nothing runs them and nobody wants a tree of test pages appearing in the CMS. Everywhere
    // else it is wanted — including the deployed DEV and QA apps, where a developer reproducing a
    // layout problem needs the same pages the browser suite uses.
    //
    // Deliberately a bare not-Production test rather than the Dev:ToolsEnabled gate the /dev/*
    // surfaces use: that flag is not set on deployed DEV, and switching it on there to compensate
    // would enable dev impersonation as a side effect.
    private bool FixtureSeedingAllowed => !hostEnvironment.IsProduction();

    // If someone lands on the seed URL as a GET — a stale bookmark, an out-of-date link
    // that hasn't picked up the POST-form rendering, or a copy-pasted URL — bounce them
    // back to /admin/pages with a helpful banner rather than a bare 404 (which the raw
    // HttpPost-only route otherwise produces).
    [HttpGet("/admin/pages/sample-seed")]
    [RequireAdminSection(AdminNavKeys.SeedSamplePages)]
    public IActionResult SampleSeedGet()
    {
        TempData["SampleSeedResult"] =
            "Use the ‘Seed sample CMS pages’ button from the Test data menu under System administration " +
            "(this URL only accepts an antiforgery-protected POST).";
        return Redirect("/admin/pages");
    }

    // ── Rename (Title + Slug) ─────────────────────────────────────────────────

    // Renames the page's URL segment and/or Title. When the segment changes, all descendant
    // page URLs are rewritten atomically. The UI shows a confirm-modal warning before this
    // POST fires so the change is deliberate.
    [HttpPost("/admin/pages/{id:guid}/rename")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rename(
        Guid id, string? segment, string? title, string? subtitle, string? pageName,
        bool? showInMenu, bool? appearInSearch, string? keywords)
    {
        var result = await pageNodeService.RenameNodeAsync(
            id, segment ?? string.Empty, title ?? string.Empty, subtitle, pageName, User?.Identity?.Name);

        // The details form always posts showInMenu + appearInSearch values (hidden false input +
        // optional true checkbox) and Keywords (an <input type=text>, possibly empty). Save all
        // three alongside the rename outcome; a rename failure still leaves them unchanged,
        // which is the safe direction.
        if (result == RenameNodeResult.Ok && showInMenu.HasValue)
        {
            await pageNodeService.SetShowInMenuAsync(id, showInMenu.Value, User?.Identity?.Name);
        }
        if (result == RenameNodeResult.Ok && appearInSearch.HasValue)
        {
            await pageNodeService.SetAppearInSearchAsync(id, appearInSearch.Value, User?.Identity?.Name);
        }
        if (result == RenameNodeResult.Ok)
        {
            await pageNodeService.SetKeywordsAsync(id, keywords, User?.Identity?.Name);
        }

        TempData["RenameResult"] = result switch
        {
            RenameNodeResult.Ok              => "Saved.",
            RenameNodeResult.NotFound        => "Page not found.",
            RenameNodeResult.InvalidSegment  => "URL segment can only contain lowercase letters, numbers and single hyphens, for example my-page.",
            RenameNodeResult.PathConflict    => "Another page already uses that URL.",
            _                                => null
        };

        // Land back on the Properties tab so the editor sees the banner without hunting.
        return Redirect($"/admin/pages/{id}/edit#properties");
    }

    // ── Copy page ─────────────────────────────────────────────────────────────

    // Clones a page as a sibling: fresh Guid, all versions preserved, segment/title suffixed
    // with '-copy'. Redirects to the copy's edit page so the operator can immediately rename or
    // continue authoring. GUID-preserving import matches on the source's stable identity, so
    // making a copy is a safe fallback when someone realises a bundle import overwrote a page
    // that shared a segment with something else.
    [HttpPost("/admin/pages/{id:guid}/copy")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Copy(Guid id)
    {
        var copy = await pageNodeService.CopyPageAsync(id, User?.Identity?.Name);
        if (copy is null) return NotFound();
        TempData["RenameResult"] = "Copied. Change the segment and title to something meaningful before publishing.";
        return Redirect($"/admin/pages/{copy.Id}/edit#properties");
    }

    // ── Node delete ───────────────────────────────────────────────────────────

    [HttpGet("/admin/pages/{id:guid}/delete")]
    public async Task<IActionResult> DeleteConfirm(Guid id)
    {
        var node = await pageNodeService.GetNodeByIdAsync(id);
        if (node is null) return NotFound();

        var tree = await pageNodeService.GetTreeAsync();
        var hasChildren = tree.Any(n => n.ParentId == id);

        return View("Delete", new PageNodeDeleteViewModel
        {
            Id = id,
            Title = node.Title,
            HasChildren = hasChildren
        });
    }

    [HttpPost("/admin/pages/{id:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePost(Guid id)
    {
        var node = await pageNodeService.GetNodeByIdAsync(id);
        if (node is null) return NotFound();

        try
        {
            // Capture the parent BEFORE deleting — GetNodeByIdAsync on a soft-deleted node
            // returns null, so we couldn't recover it after the delete.
            var parentId = node.ParentId;
            await pageNodeService.DeleteAsync(id, User?.Identity?.Name);
            // Land on the deleted page's parent so the editor stays in context rather than
            // getting bumped all the way back to the root — or spinning on the just-deleted
            // page's URL. Falls back to the root when the deleted page had no parent.
            return parentId.HasValue
                ? Redirect($"/admin/pages/{parentId.Value}")
                : Redirect("/admin/pages");
        }
        catch (InvalidOperationException)
        {
            var tree = await pageNodeService.GetTreeAsync();
            var hasChildren = tree.Any(n => n.ParentId == id);
            return View("Delete", new PageNodeDeleteViewModel
            {
                Id = id,
                Title = node.Title,
                HasChildren = hasChildren,
                Error = "Cannot delete: remove or move its child pages first."
            });
        }
    }

    // ── Node reorder ──────────────────────────────────────────────────────────

    [HttpPost("/admin/pages/{id:guid}/move")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(Guid id, string direction)
    {
        if (direction is not ("up" or "down"))
            return BadRequest();
        var node = await pageNodeService.GetNodeByIdAsync(id);
        if (node is null) return NotFound();
        await pageNodeService.MoveAsync(id, direction);
        // Redirect back to the parent's grid so the new order is immediately visible.
        return node.ParentId.HasValue
            ? Redirect($"/admin/pages/{node.ParentId.Value}")
            : Redirect("/admin/pages");
    }

    // Drag/drop endpoint used by the admin nav tree. Accepts a JSON body:
    //   { newParentId: "<guid>" | null, newSortOrder: <int> }
    // Returns 200 on success, 400 on cycle / collision, 404 on unknown node.
    [HttpPost("/admin/pages/{id:guid}/move-to")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveTo(Guid id, [FromBody] MoveNodeRequest? request)
    {
        if (request is null) return BadRequest();
        var result = await pageNodeService.MoveNodeAsync(
            id, request.NewParentId, request.NewSortOrder, User?.Identity?.Name);
        return result switch
        {
            MoveNodeResult.Ok => Ok(),
            MoveNodeResult.NotFound => NotFound(),
            MoveNodeResult.Cycle => BadRequest(new { error = "cycle", message = "Cannot move a page under itself." }),
            MoveNodeResult.PathConflict => BadRequest(new { error = "path-conflict", message = "Another page already exists at the target URL." }),
            _ => BadRequest(),
        };
    }

    public sealed class MoveNodeRequest
    {
        public Guid? NewParentId { get; set; }
        public int NewSortOrder { get; set; }
    }

    // ── Content widget-editor mutation routes ─────────────────────────────────
    // All four routes are namespaced under /content/ so they cannot collide with
    // the node-level page-delete route /admin/pages/{id}/delete.
    // ActionBase for the node editor = /admin/pages/{id}/content.

    [HttpPost("/admin/pages/{id:guid}/content/add")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentAdd(Guid id, string path, string? widgetType, string? regionLayout)
    {
        // M-01: guard against fabricated GUIDs reaching the content editor
        if (await pageNodeService.GetNodeByIdAsync(id) is null) return NotFound();

        var steps = TreePath.Parse(path);

        if (!string.IsNullOrEmpty(widgetType))
            await nodeContentEditor.AddWidgetAsync(id, steps, widgetType, User?.Identity?.Name);
        else if (Enum.TryParse<RegionLayout>(regionLayout, out var layout))
            await nodeContentEditor.AddRegionAsync(id, steps, layout, User?.Identity?.Name);

        return Redirect($"/admin/pages/{id}/edit");
    }

    [HttpPost("/admin/pages/{id:guid}/content/move")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentMove(Guid id, string path, string direction)
    {
        // M-01: guard against fabricated GUIDs reaching the content editor
        if (await pageNodeService.GetNodeByIdAsync(id) is null) return NotFound();

        var steps = TreePath.Parse(path);

        if (direction == "up")
            await nodeContentEditor.MoveUpAsync(id, steps, User?.Identity?.Name);
        else
            await nodeContentEditor.MoveDownAsync(id, steps, User?.Identity?.Name);

        return Redirect($"/admin/pages/{id}/edit");
    }

    [HttpPost("/admin/pages/{id:guid}/content/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentDelete(Guid id, string path)
    {
        // M-01: guard against fabricated GUIDs reaching the content editor
        if (await pageNodeService.GetNodeByIdAsync(id) is null) return NotFound();

        await nodeContentEditor.DeleteAsync(id, TreePath.Parse(path), User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    [HttpPost("/admin/pages/{id:guid}/content/move-to")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentMoveTo(Guid id, string fromPath, string toPath)
    {
        if (await pageNodeService.GetNodeByIdAsync(id) is null) return NotFound();
        await nodeContentEditor.MoveToAsync(id, TreePath.Parse(fromPath), TreePath.Parse(toPath), User?.Identity?.Name);
        return Redirect($"/admin/pages/{id}/edit");
    }

    [HttpPost("/admin/pages/{id:guid}/content/widget")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ContentWidget(
        Guid id, string path, string type,
        [FromForm] Dictionary<string, string?>? props,
        [FromForm] string[]? scopePages = null,
        [FromForm] bool scopePicker = false)
    {
        // M-01: guard against fabricated GUIDs reaching the content editor
        if (await pageNodeService.GetNodeByIdAsync(id) is null) return NotFound();

        var fields = new Dictionary<string, string?>(props ?? new Dictionary<string, string?>());
        // The page picker posts one checkbox per ticked page, valued with the page's id; together
        // they are the widget's pages, and nothing ticked means the whole site. Ids are stored
        // (scopePageIds) so the widget keeps its pages when they are renamed or moved. A ticked
        // value that is not an id is a path an older widget held that matches no page; it stays
        // in the path scope rather than being dropped. Any other path scope the widget held is
        // replaced by the ticks, so saving a widget from before ids were stored moves it to ids.
        //
        // The picker also posts a marker, because without it an unticked picker and a save that
        // never showed one look the same, and a save without the picker (a seed script, a
        // scripted edit) must keep the pages it posts, by id or by path.
        if (type is "search" or "results")
        {
            if (scopePicker)
            {
                var ticked = scopePages ?? [];
                var ids = ticked.Where(v => Guid.TryParse(v, out _));
                fields["scopePageIds"] = ScopePageIds.Normalise(string.Join(',', ids)) ?? "";
                fields["scope"] = SearchScope.Normalise(string.Join(',', ticked.Except(ids))) ?? "";
            }
            else
            {
                fields["scopePageIds"] = ScopePageIds.Normalise(fields.GetValueOrDefault("scopePageIds")) ?? "";
                fields["scope"] = SearchScope.Normalise(fields.GetValueOrDefault("scope")) ?? "";
            }
        }

        var built = WidgetPropsBuilder.Build(type, fields);
        var saved = await nodeContentEditor.UpdateWidgetAsync(id, TreePath.Parse(path), built, User?.Identity?.Name);
        if (!saved.IsValid)
        {
            // Nothing was saved. The editor shows the errors and what was posted, at the widget.
            new WidgetEditError(path, saved.Errors, fields).Save(TempData);
            return Redirect($"/admin/pages/{id}/edit#widget-{path}");
        }
        return Redirect($"/admin/pages/{id}/edit");
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<IActionResult> WikiEditViewAsync(Guid id, PageNodeDto node)
    {
        // Load draft if one exists, else the latest published version's content.
        // Avoids editing a blank document after a wiki page has been published (no draft remains).
        var content = await pageNodeService.GetWorkingOrLatestContentAsync(id);
        var isPublished = await pageNodeService.IsPublishedAsync(id);
        var versions = await pageNodeService.GetVersionsAsync(id);
        var vm = new PageTreeAdminWikiEditViewModel
        {
            NodeId      = id,
            NodeTitle   = node.Title,
            Content     = content ?? string.Empty,
            PagePath    = node.Path,
            IsPublished = isPublished,
            Versions    = versions
        };
        return View("WikiEdit", vm);
    }

    // The count is shown to every editor. The list of people (email addresses) is personal data, so it is
    // loaded only for a user who holds both the page-followers and the subscribers sections, the same
    // pair the unsubscribe action demands. The view only renders what this puts in the model.
    private async Task<PageFollowersTabModel> BuildSubscribersTabAsync(Guid id, string? fq, int fpage)
    {
        var count = await subscriptions.CountPageFollowersAsync(id);
        var listName = await pageFollowers.GetPageListNameAsync(id);
        var canSee = await adminAccess.CanAccessAsync(User, AdminNavKeys.PageFollowers)
            && await adminAccess.CanAccessAsync(User, AdminNavKeys.Subscribers);
        if (!canSee) return new PageFollowersTabModel { PageId = id, Count = count, ListName = listName };

        var filter = fq?.Trim();
        if (string.IsNullOrEmpty(filter)) filter = null;
        else if (filter.Length > MaxFollowerFilterLength) filter = filter[..MaxFollowerFilterLength];
        var rawSize = await settingService.GetIntAsync(SettingKeys.CmsPageLength);
        var pageSize = rawSize > 0 ? rawSize : DefaultPageLength;

        // The service keeps the page between 1 and the last page.
        var result = await pageFollowers.GetFollowersAsync(id, filter, fpage, pageSize);

        // Email addresses must not be cached or kept in the history.
        Response.NoStore();

        var baseUrl = $"/admin/pages/{id}/edit";
        const string fragment = "#subscribers";
        return new PageFollowersTabModel
        {
            PageId = id, Count = count, CanSeeFollowers = true, ListName = listName,
            Followers = new PageFollowersPartialModel
            {
                ListName = listName, CanRenameList = true, CanOpenSubscribers = true,
                ListVersion = await pageFollowers.GetPageListVersionAsync(id),
                PageId = id, Rows = result.Items, Total = result.Total, Page = result.Page,
                PageSize = result.PageSize, Filter = filter, BaseUrl = baseUrl, Fragment = fragment,
                FilterParam = SubscribersFilterParam, PageParam = SubscribersPageParam,
                ReturnUrl = baseUrl + PageFollowerUrls.Query(filter, result.Page, SubscribersFilterParam, SubscribersPageParam) + fragment
            }
        };
    }

    private async Task<IActionResult> ContentEditViewAsync(Guid id, PageNodeDto node, string? fq, int fpage)
    {
        var json = await pageNodeService.GetWorkingOrLatestContentAsync(id) ?? "[]";
        var tree = ContentPageJson.Deserialize(json) ?? [];
        var isPublished = await pageNodeService.IsPublishedAsync(id);
        var versions = await pageNodeService.GetVersionsAsync(id);

        // Zero when the editor has no send grant, or when no email rule covers this page, so the
        // notify button is simply absent rather than shown and then refused — the page editor
        // never offers what the rules forbid. Uses the notifier's own recipient count, not
        // ISubscriptionReader.CountPageFollowersAsync (which deliberately counts suppressed
        // followers for a different purpose) — the button must show the same figure the
        // confirmation page and the actual send will use.
        var canNotify = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationSend)
            && await publishNotifier.CanNotifyAsync(id);
        var watchers = canNotify ? await publishNotifier.CountRecipientsAsync(id) : 0;

        // Every widget's editor can offer the site's pages, e.g. to limit a search to some of them.
        ViewData[PageScopePickerModel.ViewDataKey] = PageScopePickerModel.From(await pageNodeService.GetTreeAsync());

        // A subscribe widget's editor shows the name of the list it feeds. Read once for every widget.
        var subscribersTab = await BuildSubscribersTabAsync(id, fq, fpage);
        ViewData[PageFollowersTabModel.ListNameViewDataKey] = subscribersTab.ListName;
        return View("~/Views/ContentPage/Edit.cshtml", new ContentPageEditViewModel
        {
            ActionBase        = $"/admin/pages/{id}/content",
            NodeId            = id,
            Title             = node.Title,
            Segment           = node.Segment,
            Subtitle          = node.Subtitle,
            PageName          = node.PageName,
            ShowInMenu        = node.ShowInMenu,
            AppearInSearch    = node.AppearInSearch,
            Keywords          = node.Keywords,
            Content           = tree,
            PagePath          = node.Path,
            ShowInlinePublish = false,
            IsPublished       = isPublished,
            Versions          = versions,
            WatcherCount      = watchers,
            FollowerCount     = subscribersTab.Count,
            Subscribers       = subscribersTab
        });
    }

    // ── breadcrumb helper ─────────────────────────────────────────────────────

    /// <summary>
    /// Builds the ancestor chain for the GDS breadcrumb: from root down to the selected node's
    /// immediate parent (ordered root → parent). The selected node itself is rendered as the
    /// plain-text current crumb in the view; this list contains only the clickable links before it.
    /// </summary>
    private static IReadOnlyList<(Guid Id, string Title)> BuildBreadcrumb(
        List<PageNodeTreeItemDto> allItems, Guid? startParentId)
    {
        var chain = new List<(Guid Id, string Title)>();
        var parentId = startParentId;
        while (parentId.HasValue)
        {
            var ancestor = allItems.FirstOrDefault(n => n.Id == parentId.Value);
            if (ancestor is null) break;
            chain.Insert(0, (ancestor.Id, ancestor.Title));
            parentId = ancestor.ParentId;
        }
        return chain;
    }

    // ── form helpers ─────────────────────────────────────────────────────────

    private async Task<ViewResult> FormWithError(
        Guid? parentId, string pageType, string segment, string title, string error)
    {
        string? parentTitle = null;
        if (parentId.HasValue)
        {
            var p = await pageNodeService.GetNodeByIdAsync(parentId.Value);
            parentTitle = p?.Title;
        }
        return View("New", BuildViewModel(parentId, parentTitle, pageType, segment, title, error));
    }

    private static NewPageViewModel BuildViewModel(
        Guid? parentId, string? parentTitle, string pageType, string segment, string title, string? error) =>
        new()
        {
            ParentId = parentId,
            ParentTitle = parentTitle,
            PageType = pageType,
            Segment = segment,
            Title = title,
            Error = error
        };
}
