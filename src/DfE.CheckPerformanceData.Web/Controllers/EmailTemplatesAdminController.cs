using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The email template CMS admin area: create, edit, preview, publish, and see the version history
// of every administrator-authored email this service sends.
[RequireAdminSection(AdminNavKeys.NotificationTemplates)]
public sealed class EmailTemplatesAdminController(
    IEmailTemplateService templates,
    IEmailTemplatePreviewService previews,
    IAdminAccessPolicy adminAccess,
    ICurrentUserService currentUser,
    IOptions<NotifySettings> notifySettings) : Controller
{
    private const string ResultBannerKey = "EmailTemplateResult";

    [HttpGet("/admin/notifications/templates")]
    public async Task<IActionResult> Index(string? show, CancellationToken cancellationToken)
    {
        var filter = TemplateListFilters.Parse(show);
        var all = await templates.GetListAsync(filter, cancellationToken);
        return View(new EmailTemplateIndexViewModel { Templates = all, Filter = filter });
    }

    [HttpGet("/admin/notifications/templates/new")]
    public IActionResult New() =>
        View(new EmailTemplateCreateViewModel { Triggers = EmailTemplateCatalogue.Triggers });

    [HttpPost("/admin/notifications/templates/new")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string? name, string? description, string? trigger, CancellationToken cancellationToken)
    {
        var errors = ValidateNameAndDescription(name, description);
        if (string.IsNullOrWhiteSpace(trigger) || EmailTemplateCatalogue.ForTrigger(trigger) is null)
        {
            errors.Add(new TemplateValidationError("Trigger", "Select what this email is for"));
        }

        if (errors.Count > 0)
        {
            return View("New", new EmailTemplateCreateViewModel
            {
                Name = name, Description = description, Trigger = trigger,
                Triggers = EmailTemplateCatalogue.Triggers, Errors = errors
            });
        }

        var canonicalTrigger = EmailTemplateCatalogue.ForTrigger(trigger!)!.Trigger;
        var id = await templates.CreateAsync(name!.Trim(), NullIfBlank(description), canonicalTrigger, currentUser.UserId, cancellationToken);
        TempData[ResultBannerKey] = $"Created {name}.";
        return Redirect($"/admin/notifications/templates/{id}");
    }

    [HttpGet("/admin/notifications/templates/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var model = await WithArchiveStateAsync(await BuildEditViewModelAsync(detail, cancellationToken), cancellationToken);
        return View(model);
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/save")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken) =>
        await SaveInternalAsync(id, form, cancellationToken, andThen: null);

    [HttpPost("/admin/notifications/templates/{id:guid}/save-and-preview")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAndPreview(Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken) =>
        await SaveInternalAsync(id, form, cancellationToken, andThen: async () =>
        {
            var detail = await templates.GetDetailAsync(id, cancellationToken);
            var draftVersion = detail?.Draft?.VersionId ?? detail?.Published?.VersionId;
            return draftVersion is null
                ? Redirect($"/admin/notifications/templates/{id}")
                : Redirect($"/admin/notifications/templates/{id}/versions/{draftVersion}/preview");
        });

    [HttpPost("/admin/notifications/templates/{id:guid}/publish")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> Publish(Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var trigger = detail.Summary.Trigger;
        var errors = EmailTemplateValidator.Validate(trigger, form.Subject, form.Body, forPublish: true);
        if (errors.Count > 0)
        {
            return View("Edit", await BuildEditViewModelAsync(detail, cancellationToken, form, errors));
        }

        // No draft and the words of the live version: there is nothing to publish. Publishing the
        // current draft here instead could publish one that another editor started since.
        if (detail.Draft is null && TextUnchanged(detail.Published, form.Subject, form.Body))
        {
            TempData[ResultBannerKey] = "There are no unpublished changes to publish.";
            return Redirect($"/admin/notifications/templates/{id}");
        }

        // The posted words are saved and that exact revision is published. If another editor
        // saves in between, the service refuses and the edit page shows why.
        var replaced = detail.Summary.PublishedVersion;
        var outcome = await templates.SaveAndPublishAsync(
            id, form.Subject ?? string.Empty, form.Body ?? string.Empty, currentUser.UserId, form.Revision,
            cancellationToken);

        switch (outcome.Status)
        {
            case TemplatePublishStatus.Invalid:
                // The save may have gone in before the publish was refused. The page then shows the
                // revision it saved, so the next save is not refused as stale. When another editor
                // caused the refusal, the page keeps the revision it was opened at.
                var reloaded = await templates.GetDetailAsync(id, cancellationToken);
                return View("Edit", await BuildEditViewModelAsync(
                    reloaded!, cancellationToken, form, outcome.Errors,
                    keepPostedRevision: outcome.Errors.Any(TemplateRevisionMessages.IsAboutAnotherEditor)));
            case TemplatePublishStatus.NothingToPublish:
                TempData[ResultBannerKey] = "There are no unpublished changes to publish.";
                break;
            default:
                TempData[ResultBannerKey] = replaced is null
                    ? $"Version {outcome.VersionId} is now in use."
                    : $"Version {outcome.VersionId} is now in use. It replaces version {replaced}.";
                break;
        }

        return Redirect($"/admin/notifications/templates/{id}");
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/save-and-schedule")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> SaveAndSchedule(Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var errors = EmailTemplateValidator.Validate(detail.Summary.Trigger, form.Subject, form.Body, forPublish: false);
        if (errors.Count > 0)
        {
            return View("Edit", await BuildEditViewModelAsync(detail, cancellationToken, form, errors));
        }

        if (detail.Draft is not null || !TextUnchanged(detail.Published, form.Subject, form.Body))
        {
            var status = await templates.SaveDraftAtRevisionAsync(
                id, form.Subject ?? string.Empty, form.Body ?? string.Empty, currentUser.UserId, form.Revision,
                cancellationToken);
            if (status == TemplateSaveStatus.Stale) return await StaleSaveViewAsync(id, form, cancellationToken);
        }

        var reloaded = await templates.GetDetailAsync(id, cancellationToken);
        var draftVersion = reloaded?.Draft?.VersionId;
        if (draftVersion is null)
        {
            TempData[ResultBannerKey] = "There are no unpublished changes to schedule.";
            return Redirect($"/admin/notifications/templates/{id}");
        }

        return Redirect($"/admin/notifications/templates/{id}/versions/{draftVersion}/schedule");
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/details")]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        return View(new EmailTemplateDetailsViewModel
        {
            Id = id, Name = detail.Summary.Name, Description = detail.Summary.Description,
            Key = detail.Summary.Key, TriggerLabel = EmailTemplateIndexViewModel.TriggerLabel(detail.Summary.Trigger)
        });
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/details")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDetails(Guid id, string? name, string? description, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var errors = ValidateNameAndDescription(name, description);
        if (errors.Count > 0)
        {
            var detail = await templates.GetDetailAsync(id, cancellationToken);
            if (detail is null) return NotFound();

            return View("Details", new EmailTemplateDetailsViewModel
            {
                Id = id, Name = name, Description = description, Key = detail.Summary.Key,
                TriggerLabel = EmailTemplateIndexViewModel.TriggerLabel(detail.Summary.Trigger), Errors = errors
            });
        }

        var updated = await templates.UpdateDetailsAsync(id, name!.Trim(), NullIfBlank(description), currentUser.UserId, cancellationToken);
        if (!updated) return NotFound();

        TempData[ResultBannerKey] = "Saved.";
        return Redirect($"/admin/notifications/templates/{id}");
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/versions")]
    public async Task<IActionResult> Versions(Guid id, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var versions = await templates.GetVersionsAsync(id, cancellationToken);
        var deletedCount = await templates.GetDeletedVersionCountAsync(id, cancellationToken);
        var canManageDates = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationTemplatePublish);

        return View(new EmailTemplateVersionsViewModel
        {
            Id = id, Name = detail.Summary.Name, Versions = versions,
            DeletedCount = deletedCount, CanManageDates = canManageDates,
            ArchivedAtUtc = detail.Summary.ArchivedAtUtc, ArchivedBy = detail.Summary.ArchivedBy,
            History = await templates.GetHistoryAsync(id, cancellationToken)
        });
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/versions/{version:int}/preview")]
    public async Task<IActionResult> Preview(Guid id, int version, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
        if (versionDto is null) return NotFound();

        var trigger = detail.Summary.Trigger;
        var sampleValues = EmailTemplateCatalogue.SampleValues(trigger, notifySettings.Value.LinkBaseUrl);
        var composed = await templates.RenderVersionAsync(id, version, sampleValues, cancellationToken);
        if (composed is null) return NotFound();

        var preview = await previews.PreviewAsync(versionDto.Id, versionDto.MinorVersion, trigger, composed, cancellationToken);

        return View(new EmailTemplatePreviewViewModel
        {
            Id = id,
            Name = detail.Summary.Name,
            VersionId = version,
            IsLive = versionDto.IsLive,
            IsDraft = versionDto.PublishFromUtc is null,
            ArchivedAtUtc = detail.Summary.ArchivedAtUtc,
            ArchivedBy = detail.Summary.ArchivedBy,
            TriggerLabel = EmailTemplateIndexViewModel.TriggerLabel(trigger),
            Preview = preview,
            SampleValues = sampleValues.Select(kv => (kv.Key, kv.Value ?? string.Empty)).ToList(),
            MarkdownWarnings = NotifyMarkdownConformance.FindUnsupported(versionDto.Body)
        });
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/versions/{version:int}/schedule")]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> Schedule(Guid id, int version, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();
        var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
        if (versionDto is null) return NotFound();

        return View(await BuildScheduleViewModelAsync(detail.Summary.Name, id, versionDto, cancellationToken));
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/schedule")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> SaveSchedule(
        Guid id, int version, EmailTemplateScheduleForm form, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();
        var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
        if (versionDto is null) return NotFound();

        var errors = new List<TemplateValidationError>();
        DateTime? fromUtc = versionDto.IsLive ? versionDto.PublishFromUtc : null;

        if (!versionDto.IsLive)
        {
            switch (form.StartOption)
            {
                case "now":
                    fromUtc = null;
                    break;
                case "at":
                    if (EmailTemplateScheduleForm.TryParseUtc(form.StartAt, out var parsedFrom, out var startError))
                    {
                        fromUtc = parsedFrom;
                    }
                    else
                    {
                        errors.Add(new TemplateValidationError("StartAt", startError!));
                    }

                    break;
                default:
                    errors.Add(new TemplateValidationError("StartOption", "Select when to start sending this version"));
                    break;
            }
        }

        DateTime? toUtc = null;
        if (!string.IsNullOrWhiteSpace(form.EndAt))
        {
            if (EmailTemplateScheduleForm.TryParseUtc(form.EndAt, out var parsedTo, out var endError))
            {
                toUtc = parsedTo;
            }
            else
            {
                errors.Add(new TemplateValidationError("EndAt", endError!));
            }
        }

        if (errors.Count > 0)
        {
            return View("Schedule", await BuildScheduleViewModelAsync(detail.Summary.Name, id, versionDto, cancellationToken, form, errors));
        }

        var outcome = await templates.ScheduleVersionAsync(id, version, fromUtc, toUtc, currentUser.UserId, cancellationToken);
        // NoChange means a second, no-JS double submit read the version as already matching what
        // was asked for (most often "now" landing after an earlier request had already published
        // it) — a successful outcome from the admin's point of view, not a validation failure with
        // nothing to say about it.
        if (outcome.Status is not (TemplateScheduleStatus.Scheduled or TemplateScheduleStatus.NoChange))
        {
            return View("Schedule", await BuildScheduleViewModelAsync(detail.Summary.Name, id, versionDto, cancellationToken, form, outcome.Errors));
        }

        TempData[ResultBannerKey] = versionDto.IsLive
            ? (toUtc is null
                ? $"Version {version} will keep being used with no end date."
                : $"Version {version} will stop being used at {toUtc.Value.ToUtcString()}.")
            : (fromUtc is null
                ? $"Version {version} is now in use."
                : $"Version {version} will be used from {fromUtc.Value.ToUtcString()}.");
        return Redirect($"/admin/notifications/templates/{id}/versions");
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/schedule/cancel")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> CancelSchedule(Guid id, int version, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var outcome = await templates.CancelScheduleAsync(id, version, currentUser.UserId, cancellationToken);
        if (outcome.Status != TemplateScheduleStatus.Scheduled)
        {
            var detail = await templates.GetDetailAsync(id, cancellationToken);
            if (detail is null) return NotFound();
            var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
            if (versionDto is null) return NotFound();

            return View("Schedule", await BuildScheduleViewModelAsync(detail.Summary.Name, id, versionDto, cancellationToken, errors: outcome.Errors));
        }

        TempData[ResultBannerKey] = $"The schedule for version {version} has been cancelled.";
        return Redirect($"/admin/notifications/templates/{id}/versions");
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/versions/{version:int}/delete")]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> ConfirmDelete(Guid id, int version, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();
        var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
        if (versionDto is null) return NotFound();

        var check = await templates.CheckDeleteAsync(id, version, cancellationToken);
        if (check.Status == TemplateVersionDeleteStatus.NotFound) return NotFound();

        return View(new EmailTemplateDeleteViewModel
        {
            Id = id, Name = detail.Summary.Name, Version = versionDto, Check = check
        });
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/versions/{version:int}/delete")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> Delete(Guid id, int version, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var outcome = await templates.DeleteVersionAsync(id, version, currentUser.UserId, cancellationToken);

        if (outcome.Status == TemplateVersionDeleteStatus.NotFound) return NotFound();

        if (outcome.Status == TemplateVersionDeleteStatus.Refused)
        {
            var detail = await templates.GetDetailAsync(id, cancellationToken);
            if (detail is null) return NotFound();
            var versionDto = await templates.GetVersionAsync(id, version, cancellationToken);
            if (versionDto is null) return NotFound();

            return View("ConfirmDelete", new EmailTemplateDeleteViewModel
            {
                Id = id, Name = detail.Summary.Name, Version = versionDto, Check = outcome, Posted = true
            });
        }

        TempData[ResultBannerKey] = $"Version {version} deleted.";
        return Redirect($"/admin/notifications/templates/{id}/versions");
    }

    // Archiving a whole template. The page's button and reasons come from the same check the POST
    // re-runs, so what the page offers can never be more than the server will do.
    [HttpGet("/admin/notifications/templates/{id:guid}/archive")]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> ConfirmArchiveTemplate(Guid id, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var check = await templates.CheckTemplateArchiveAsync(id, cancellationToken);
        if (check.Status == TemplateArchiveStatus.NotFound) return NotFound();
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        return View("ConfirmArchiveTemplate", new EmailTemplateArchiveTemplateViewModel
        {
            Id = id, Name = detail.Summary.Name, Reasons = check.Reasons
        });
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/archive")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> ArchiveTemplate(Guid id, CancellationToken cancellationToken)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var outcome = await templates.ArchiveTemplateAsync(id, currentUser.UserId, cancellationToken);
        if (outcome.Status == TemplateArchiveStatus.NotFound) return NotFound();

        if (outcome.Status == TemplateArchiveStatus.Refused)
        {
            var errors = new List<TemplateValidationError>
            {
                new("archive-template", "You cannot archive this template because: " + string.Join("; ", outcome.Reasons))
            };
            var model = await BuildEditViewModelAsync(detail, cancellationToken, errors: errors);
            return View("Edit", await WithArchiveStateAsync(model, cancellationToken));
        }

        TempData[ResultBannerKey] = $"Template '{detail.Summary.Name}' archived.";
        return Redirect("/admin/notifications/templates");
    }

    // Restoring an archived template. It is never blocked, so there is no check to show: the page only
    // asks for confirmation. A template that is already active has nothing to confirm.
    [HttpGet("/admin/notifications/templates/{id:guid}/restore")]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> ConfirmRestoreTemplate(Guid id, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();
        if (!detail.Summary.IsArchived) return Redirect($"/admin/notifications/templates/{id}");

        return View("ConfirmRestoreTemplate", new EmailTemplateRestoreViewModel { Id = id, Name = detail.Summary.Name });
    }

    [HttpPost("/admin/notifications/templates/{id:guid}/restore")]
    [ValidateAntiForgeryToken]
    [RequireAdminSection(AdminNavKeys.NotificationTemplatePublish)]
    public async Task<IActionResult> RestoreTemplate(Guid id, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);

        var outcome = await templates.RestoreTemplateAsync(id, currentUser.UserId, cancellationToken);
        switch (outcome.Status)
        {
            case TemplateRestoreStatus.NotFound:
                return NotFound();
            case TemplateRestoreStatus.Restored:
                TempData[ResultBannerKey] = $"Template '{detail?.Summary.Name}' restored.";
                break;
        }

        return Redirect($"/admin/notifications/templates/{id}");
    }

    // ── Internals ───────────────────────────────────────────────────────────
    // An archived template is read-only. Every change to one comes through here first, so the answer
    // does not depend on the page having hidden the button: the person goes back to the read-only page,
    // which says why. An unknown template falls through to the action's own 404.
    private async Task<IActionResult?> RefuseIfArchivedAsync(Guid id, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        return detail is { Summary.IsArchived: true } ? Redirect($"/admin/notifications/templates/{id}") : null;
    }


    // Adds what the edit page needs to offer (or explain the absence of) the archive button. Only for
    // someone who may archive: everyone else sees nothing about it.
    private async Task<EmailTemplateEditViewModel> WithArchiveStateAsync(
        EmailTemplateEditViewModel model, CancellationToken cancellationToken)
    {
        if (model.IsArchived || !model.CanPublish) return model;

        var check = await templates.CheckTemplateArchiveAsync(model.Id, cancellationToken);
        return check.Status switch
        {
            TemplateArchiveStatus.Allowed => model with { CanArchiveTemplate = true },
            TemplateArchiveStatus.Refused => model with { CannotArchiveReasons = check.Reasons },
            _ => model
        };
    }

    private async Task<IActionResult> SaveInternalAsync(
        Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken, Func<Task<IActionResult>>? andThen)
    {
        if (await RefuseIfArchivedAsync(id, cancellationToken) is { } archived) return archived;
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var errors = EmailTemplateValidator.Validate(detail.Summary.Trigger, form.Subject, form.Body, forPublish: false);
        if (errors.Count > 0)
        {
            return View("Edit", await BuildEditViewModelAsync(detail, cancellationToken, form, errors));
        }

        var saved = detail.Draft is not null || !TextUnchanged(detail.Published, form.Subject, form.Body);
        if (saved)
        {
            var status = await templates.SaveDraftAtRevisionAsync(
                id, form.Subject ?? string.Empty, form.Body ?? string.Empty, currentUser.UserId, form.Revision,
                cancellationToken);
            if (status == TemplateSaveStatus.Stale) return await StaleSaveViewAsync(id, form, cancellationToken);
        }

        if (andThen is not null) return await andThen();

        // Saying "Draft saved." when there was neither an existing draft nor any change to make one
        // from sends an administrator to look for a draft that was never created.
        TempData[ResultBannerKey] = saved ? "Draft saved." : "There are no changes to save.";
        return Redirect($"/admin/notifications/templates/{id}");
    }

    // Another editor saved since this page was opened. The page is shown again with the words this
    // editor typed and the revision it was opened at, so a second press of Save is refused too
    // until the page is reloaded.
    private async Task<IActionResult> StaleSaveViewAsync(
        Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken)
    {
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();
        return View("Edit", await BuildEditViewModelAsync(
            detail, cancellationToken, form, [new TemplateValidationError("Body", TemplateRevisionMessages.StaleSave)]));
    }

    private async Task<EmailTemplateEditViewModel> BuildEditViewModelAsync(
        EmailTemplateDetail detail, CancellationToken cancellationToken,
        EmailTemplateEditForm? overrideForm = null, IReadOnlyList<TemplateValidationError>? errors = null,
        bool keepPostedRevision = true)
    {
        var canPublish = await adminAccess.CanAccessAsync(User, AdminNavKeys.NotificationTemplatePublish);
        var draft = detail.Draft;
        var current = draft ?? detail.Published;
        var definition = EmailTemplateCatalogue.ForTrigger(detail.Summary.Trigger);
        var body = overrideForm?.Body ?? current?.Body ?? string.Empty;

        return new EmailTemplateEditViewModel
        {
            Id = detail.Summary.Id,
            Name = detail.Summary.Name,
            Key = detail.Summary.Key,
            Description = detail.Summary.Description,
            TriggerLabel = definition?.Label ?? detail.Summary.Trigger,
            Placeholders = definition?.Placeholders ?? [],
            Subject = overrideForm?.Subject ?? current?.Subject ?? string.Empty,
            Body = body,
            PublishedVersion = detail.Summary.PublishedVersion,
            LiveFromUtc = detail.Published?.PublishFromUtc,
            LiveToUtc = detail.Published?.PublishToUtc,
            NextScheduledVersion = detail.Summary.NextScheduledVersion,
            NextScheduledFromUtc = detail.Summary.NextScheduledFromUtc,
            DraftVersion = draft?.VersionId,
            // A page shown again after an error keeps the revision it was first opened at, so a
            // stale page stays stale until it is reloaded.
            RevisionVersion = keepPostedRevision && overrideForm?.Revision is { } posted
                ? posted.VersionId : current?.VersionId,
            RevisionMinor = keepPostedRevision && overrideForm?.Revision is { } postedMinor
                ? postedMinor.MinorVersion : current?.MinorVersion,
            DraftSavedAtUtc = draft?.UpdatedAtUtc ?? draft?.CreatedAtUtc,
            DraftSavedBy = draft?.UpdatedBy ?? draft?.CreatedBy,
            CanPublish = canPublish,
            ArchivedAtUtc = detail.Summary.ArchivedAtUtc,
            ArchivedBy = detail.Summary.ArchivedBy,
            Errors = errors ?? [],
            MarkdownWarnings = NotifyMarkdownConformance.FindUnsupported(body)
        };
    }

    private async Task<EmailTemplateScheduleViewModel> BuildScheduleViewModelAsync(
        string templateName, Guid id, EmailTemplateVersionDto versionDto, CancellationToken cancellationToken,
        EmailTemplateScheduleForm? form = null, IReadOnlyList<TemplateValidationError>? errors = null)
    {
        var now = DateTime.UtcNow;
        var status = PageVersionStatus.Of(versionDto.IsLive, versionDto.PublishFromUtc, now);
        var canCancel = !versionDto.IsLive && versionDto.PublishFromUtc is { } from && from > now;

        string? noSuccessorWarning = null;
        if (versionDto.IsLive)
        {
            var proposedEnd = form?.EndAt is { Length: > 0 } text && EmailTemplateScheduleForm.TryParseUtc(text, out var parsed, out _)
                ? parsed
                : versionDto.PublishToUtc;

            if (proposedEnd is { } endUtc)
            {
                noSuccessorWarning = await NoSuccessorWarningAsync(id, versionDto.VersionId, endUtc, cancellationToken);
            }
        }

        return new EmailTemplateScheduleViewModel
        {
            Id = id,
            Name = templateName,
            VersionId = versionDto.VersionId,
            StatusLabel = status.Label,
            IsLive = versionDto.IsLive,
            CurrentFromUtc = versionDto.PublishFromUtc,
            CurrentToUtc = versionDto.PublishToUtc,
            CanCancel = canCancel,
            Form = form ?? new EmailTemplateScheduleForm
            {
                // No option preselected: GDS radios must start with nothing ticked rather than
                // guessing which of "now" or "at a date and time" the administrator means.
                StartOption = null,
                StartAt = versionDto.IsLive ? null : EmailTemplateScheduleForm.DateTimeLocalValue(versionDto.PublishFromUtc),
                EndAt = EmailTemplateScheduleForm.DateTimeLocalValue(versionDto.PublishToUtc)
            },
            Errors = errors ?? [],
            NoSuccessorWarning = noSuccessorWarning
        };
    }

    // Whether ending the live version at proposedEndUtc would leave anything else in use at that
    // instant — resolved with the same public resolver CMS pages use, over this template's current
    // windows with the version under discussion's end replaced by the value being considered.
    private async Task<string?> NoSuccessorWarningAsync(
        Guid id, int versionId, DateTime proposedEndUtc, CancellationToken cancellationToken)
    {
        var versions = await templates.GetVersionsAsync(id, cancellationToken);
        var windows = versions
            .Select(v => new PageVersionWindow(
                v.VersionId, v.PublishFromUtc, v.VersionId == versionId ? proposedEndUtc : v.PublishToUtc))
            .ToList();

        var successor = LiveVersionResolver.Resolve(windows, proposedEndUtc);
        return successor is null
            ? "No other version will be used after this one stops. Emails that use this template will not be sent until you publish or schedule another version."
            : null;
    }

    private static List<TemplateValidationError> ValidateNameAndDescription(string? name, string? description)
    {
        var errors = new List<TemplateValidationError>();
        if (string.IsNullOrWhiteSpace(name)) errors.Add(new TemplateValidationError("Name", "Enter a name"));
        else if (name.Trim().Length > 200) errors.Add(new TemplateValidationError("Name", "Name must be 200 characters or fewer"));

        if (description is { Length: > 1000 })
        {
            errors.Add(new TemplateValidationError("Description", "Description must be 1,000 characters or fewer"));
        }

        return errors;
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // Whether a posted Subject/Body is the same text that is already published — used to skip
    // creating a draft that would just be a copy of what is already live. Line endings are
    // normalised first because a textarea can round-trip "\n" as "\r\n" with no real change.
    private static bool TextUnchanged(EmailTemplateVersionDto? published, string? subject, string? body) =>
        published is not null &&
        NormaliseLineEndings(subject) == NormaliseLineEndings(published.Subject) &&
        NormaliseLineEndings(body) == NormaliseLineEndings(published.Body);

    private static string NormaliseLineEndings(string? s) => (s ?? string.Empty).Replace("\r\n", "\n");
}
