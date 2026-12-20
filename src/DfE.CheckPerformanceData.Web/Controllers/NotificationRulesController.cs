using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Which pages offer "publish and notify", administered as data rather than left as a hard-coded
// template key. Deliberately not shortened to "Rules" anywhere — this repo already has an
// AdminRulesController for the rules engine, and the two must never be confused.
[RequireAdminSection(AdminNavKeys.NotificationRules)]
public sealed class NotificationRulesController(
    INotificationRuleService rules,
    ICurrentUserService currentUser,
    ISettingService settings) : Controller
{
    private const string ResultBannerKey = "NotificationRulesResult";
    private const string ErrorBannerKey = "NotificationRulesError";

    [HttpGet("/admin/notifications/rules")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(int page, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var pageSize = await settings.GetIntAsync(SettingKeys.CmsPageLength);
        var rows = await rules.GetPageAsync(page, pageSize, cancellationToken);
        return View(new NotificationRulesIndexViewModel
        {
            Rules = rows,
            Result = TempData[ResultBannerKey] as string,
            Error = TempData[ErrorBannerKey] as string
        });
    }

    [HttpGet("/admin/notifications/rules/new")]
    [RequiresNoStore]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        Response.NoStore();
        var (options, hasPublished) = await BuildTemplateOptionsAsync(currentKey: null, trigger: null, cancellationToken);
        var model = new NotificationRuleFormModel
        {
            IsEnabled = true,
            Trigger = EmailTemplateTriggers.PagePublished,
            TemplateOptions = options,
            HasPublishedTemplates = hasPublished,
            ListOptions = await BuildListOptionsAsync(storedKey: null, cancellationToken)
        };
        return View("Edit", model);
    }

    [HttpPost("/admin/notifications/rules/new")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Create(NotificationRuleFormModel model, CancellationToken cancellationToken)
    {
        // A refused save shows the form again, so the answer is not cached either.
        Response.NoStore();
        var result = await rules.CreateAsync(ToInput(model), currentUser.UserId, cancellationToken);
        if (!result.Succeeded)
        {
            ApplyErrors(result.Errors);
            model.Trigger = string.IsNullOrWhiteSpace(model.Trigger) ? EmailTemplateTriggers.PagePublished : model.Trigger;
            (model.TemplateOptions, model.HasPublishedTemplates) =
                await BuildTemplateOptionsAsync(model.EmailTemplateKey, trigger: null, cancellationToken);
            model.ListOptions = await BuildListOptionsAsync(storedKey: null, cancellationToken);
            return View("Edit", model);
        }

        TempData[ResultBannerKey] = $"Rule '{model.Name}' added";
        return Redirect("/admin/notifications/rules");
    }

    [HttpGet("/admin/notifications/rules/{id:guid}/edit")]
    [RequiresNoStore]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        Response.NoStore();
        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        var (options, hasPublished) = await BuildTemplateOptionsAsync(rule.EmailTemplateKey, rule.Trigger, cancellationToken);
        var model = new NotificationRuleFormModel
        {
            Id = rule.Id,
            Name = rule.Name,
            Trigger = rule.Trigger,
            ScopePathPrefix = rule.ScopePathPrefix,
            ScopeListKey = rule.ScopeListKey,
            EmailTemplateKey = rule.EmailTemplateKey,
            IsEnabled = rule.IsEnabled,
            Version = rule.Version,
            TemplateOptions = options,
            HasPublishedTemplates = hasPublished,
            ListOptions = await BuildListOptionsAsync(rule.ScopeListKey, cancellationToken)
        };
        return View("Edit", model);
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/edit")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Edit(Guid id, NotificationRuleFormModel model, CancellationToken cancellationToken)
    {
        // A refused save shows the form again, so the answer is not cached either.
        Response.NoStore();
        NotificationRuleSaveResult result;
        try
        {
            result = await rules.UpdateAsync(id, ToInput(model), currentUser.UserId, model.Version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(ex);
        }
        if (result.Id is null && result.Errors.Count == 0) return NotFound();

        if (!result.Succeeded)
        {
            ApplyErrors(result.Errors);
            model.Id = id;
            // The trigger is fixed once a rule exists: read it from the rule, not from the form.
            var existing = await rules.GetAsync(id, cancellationToken);
            if (existing is null) return NotFound();
            model.Trigger = existing.Trigger;
            (model.TemplateOptions, model.HasPublishedTemplates) =
                await BuildTemplateOptionsAsync(model.EmailTemplateKey, existing.Trigger, cancellationToken);
            model.ListOptions = await BuildListOptionsAsync(existing.ScopeListKey, cancellationToken);
            return View("Edit", model);
        }

        TempData[ResultBannerKey] = $"Rule '{model.Name}' updated";
        return Redirect("/admin/notifications/rules");
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/enable")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Enable(Guid id, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        NotificationRuleSaveResult result;
        try
        {
            result = await rules.SetEnabledAsync(id, true, currentUser.UserId, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(ex);
        }
        TempData[result.Succeeded ? ResultBannerKey : ErrorBannerKey] = result.Succeeded
            ? $"Rule '{rule.Name}' turned on"
            : result.Errors[0].Value;
        return Redirect("/admin/notifications/rules");
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/disable")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Disable(Guid id, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        try
        {
            await rules.SetEnabledAsync(id, false, currentUser.UserId, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(ex);
        }
        TempData[ResultBannerKey] = $"Rule '{rule.Name}' turned off";
        return Redirect("/admin/notifications/rules");
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/delete")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Delete(Guid id, uint? version, CancellationToken cancellationToken)
    {
        Response.NoStore();

        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        try
        {
            await rules.DeleteAsync(id, version, cancellationToken);
        }
        catch (ConcurrencyConflictException ex)
        {
            return ConflictRedirect(ex);
        }
        TempData[ResultBannerKey] = $"Rule '{rule.Name}' deleted";
        return Redirect("/admin/notifications/rules");
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private IActionResult ConflictRedirect(ConcurrencyConflictException ex)
    {
        TempData[ErrorBannerKey] = ex.Message;
        return Redirect("/admin/notifications/rules");
    }

    private static NotificationRuleInput ToInput(NotificationRuleFormModel model) => new()
    {
        Name = model.Name,
        Trigger = model.Trigger,
        ScopePathPrefix = model.ScopePathPrefix,
        ScopeListKey = model.ScopeListKey,
        EmailTemplateKey = model.EmailTemplateKey,
        IsEnabled = model.IsEnabled
    };

    private void ApplyErrors(IReadOnlyList<KeyValuePair<string, string>> errors)
    {
        foreach (var error in errors)
        {
            ModelState.AddModelError(error.Key, error.Value);
        }
    }

    // "Any mailing list" first (the blank key covers every list), then each list by name. A rule
    // can outlive its list. Its stored key is then kept as a "(deleted list)" option, so the form
    // keeps it selected. Without that option the browser posts "Any mailing list", and a save
    // widens the rule to every list. The service refuses the deleted key, so the admin must choose.
    private async Task<IReadOnlyList<SelectListItem>> BuildListOptionsAsync(
        string? storedKey, CancellationToken cancellationToken)
    {
        var choices = await rules.GetListChoicesAsync(storedKey, cancellationToken);
        var options = new List<SelectListItem> { new("Any mailing list", "") };
        options.AddRange(choices.Select(c => new SelectListItem(c.Label, c.Key)));
        return options;
    }

    // Which templates may back a rule is decided in the service (NotificationRuleChoices). A form for
    // a new rule groups them by trigger.
    private async Task<(IReadOnlyList<SelectListItem> Options, bool HasPublished)> BuildTemplateOptionsAsync(
        string? currentKey, string? trigger, CancellationToken cancellationToken)
    {
        var result = await rules.GetTemplateChoicesAsync(currentKey, trigger, cancellationToken);
        var groups = new Dictionary<string, SelectListGroup>
        {
            [EmailTemplateTriggers.PagePublished] = new() { Name = "Page published" },
            [EmailTemplateTriggers.ListJoined] = new() { Name = "Someone joins a mailing list" }
        };

        var options = new List<SelectListItem> { new("Select a template", "") };
        options.AddRange(result.Choices.Select(c => new SelectListItem(c.Label, c.Key)
        {
            Group = c.Trigger is { } t && groups.TryGetValue(t, out var group) ? group : null
        }));
        return (options, result.HasPublished);
    }
}
