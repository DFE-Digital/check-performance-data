using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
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
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var all = await templates.GetAllAsync(cancellationToken);
        return View(new EmailTemplateIndexViewModel { Templates = all });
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

        return View(await BuildEditViewModelAsync(detail, cancellationToken));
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
        var detail = await templates.GetDetailAsync(id, cancellationToken);
        if (detail is null) return NotFound();

        var trigger = detail.Summary.Trigger;
        var errors = EmailTemplateValidator.Validate(trigger, form.Subject, form.Body, forPublish: true);
        if (errors.Count > 0)
        {
            return View("Edit", await BuildEditViewModelAsync(detail, cancellationToken, form, errors));
        }

        if (detail.Draft is not null || !TextUnchanged(detail.Published, form.Subject, form.Body))
        {
            await templates.SaveDraftAsync(id, form.Subject ?? string.Empty, form.Body ?? string.Empty, currentUser.UserId, cancellationToken);
        }

        var outcome = await templates.PublishDraftAsync(id, currentUser.UserId, cancellationToken);

        switch (outcome.Status)
        {
            case TemplatePublishStatus.Invalid:
                var reloaded = await templates.GetDetailAsync(id, cancellationToken);
                return View("Edit", await BuildEditViewModelAsync(reloaded!, cancellationToken, form, outcome.Errors));
            case TemplatePublishStatus.NothingToPublish:
                TempData[ResultBannerKey] = "There are no unpublished changes to publish.";
                break;
            default:
                TempData[ResultBannerKey] = $"Version {outcome.VersionId} published. It is now what this service sends.";
                break;
        }

        return Redirect($"/admin/notifications/templates/{id}");
    }

    [HttpGet("/admin/notifications/templates/{id:guid}/details")]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken)
    {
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
        return View(new EmailTemplateVersionsViewModel { Id = id, Name = detail.Summary.Name, Versions = versions });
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
            TriggerLabel = EmailTemplateIndexViewModel.TriggerLabel(trigger),
            Preview = preview,
            SampleValues = sampleValues.Select(kv => (kv.Key, kv.Value ?? string.Empty)).ToList(),
            MarkdownWarnings = NotifyMarkdownConformance.FindUnsupported(versionDto.Body)
        });
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private async Task<IActionResult> SaveInternalAsync(
        Guid id, EmailTemplateEditForm form, CancellationToken cancellationToken, Func<Task<IActionResult>>? andThen)
    {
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
            await templates.SaveDraftAsync(id, form.Subject ?? string.Empty, form.Body ?? string.Empty, currentUser.UserId, cancellationToken);
        }

        if (andThen is not null) return await andThen();

        // Saying "Draft saved." when there was neither an existing draft nor any change to make one
        // from sends an administrator to look for a draft that was never created.
        TempData[ResultBannerKey] = saved ? "Draft saved." : "There are no changes to save.";
        return Redirect($"/admin/notifications/templates/{id}");
    }

    private async Task<EmailTemplateEditViewModel> BuildEditViewModelAsync(
        EmailTemplateDetail detail, CancellationToken cancellationToken,
        EmailTemplateEditForm? overrideForm = null, IReadOnlyList<TemplateValidationError>? errors = null)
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
            DraftSavedAtUtc = draft?.UpdatedAtUtc ?? draft?.CreatedAtUtc,
            DraftSavedBy = draft?.UpdatedBy ?? draft?.CreatedBy,
            CanPublish = canPublish,
            Errors = errors ?? [],
            MarkdownWarnings = NotifyMarkdownConformance.FindUnsupported(body)
        };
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
