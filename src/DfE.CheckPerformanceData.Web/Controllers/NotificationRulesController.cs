using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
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
    IEmailTemplateService templates,
    IMailingListAdminService mailingLists,
    ICurrentUserService currentUser) : Controller
{
    private const string ResultBannerKey = "NotificationRulesResult";
    private const string ErrorBannerKey = "NotificationRulesError";

    [HttpGet("/admin/notifications/rules")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var all = await rules.GetAllAsync(cancellationToken);
        return View(new NotificationRulesIndexViewModel
        {
            Rules = all,
            Result = TempData[ResultBannerKey] as string,
            Error = TempData[ErrorBannerKey] as string
        });
    }

    [HttpGet("/admin/notifications/rules/new")]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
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
    public async Task<IActionResult> Create(NotificationRuleFormModel model, CancellationToken cancellationToken)
    {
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
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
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
            TemplateOptions = options,
            HasPublishedTemplates = hasPublished,
            ListOptions = await BuildListOptionsAsync(rule.ScopeListKey, cancellationToken)
        };
        return View("Edit", model);
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid id, NotificationRuleFormModel model, CancellationToken cancellationToken)
    {
        var result = await rules.UpdateAsync(id, ToInput(model), currentUser.UserId, cancellationToken);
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
    public async Task<IActionResult> Enable(Guid id, CancellationToken cancellationToken)
    {
        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        var result = await rules.SetEnabledAsync(id, true, currentUser.UserId, cancellationToken);
        TempData[result.Succeeded ? ResultBannerKey : ErrorBannerKey] = result.Succeeded
            ? $"Rule '{rule.Name}' turned on"
            : result.Errors[0].Value;
        return Redirect("/admin/notifications/rules");
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/disable")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Disable(Guid id, CancellationToken cancellationToken)
    {
        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        await rules.SetEnabledAsync(id, false, currentUser.UserId, cancellationToken);
        TempData[ResultBannerKey] = $"Rule '{rule.Name}' turned off";
        return Redirect("/admin/notifications/rules");
    }

    [HttpPost("/admin/notifications/rules/{id:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var rule = await rules.GetAsync(id, cancellationToken);
        if (rule is null) return NotFound();

        await rules.DeleteAsync(id, cancellationToken);
        TempData[ResultBannerKey] = $"Rule '{rule.Name}' deleted";
        return Redirect("/admin/notifications/rules");
    }

    // ── Internals ───────────────────────────────────────────────────────────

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
        var lists = await mailingLists.GetAllAsync(cancellationToken);
        var options = new List<SelectListItem> { new("Any mailing list", "") };
        options.AddRange(lists.Select(l => new SelectListItem(l.Name, l.Key)));
        if (!string.IsNullOrEmpty(storedKey) && lists.All(l => l.Key != storedKey))
        {
            options.Add(new SelectListItem($"{storedKey} (deleted list)", storedKey));
        }

        return options;
    }

    // Only templates with a published version are offered — an administrator cannot point a new
    // or edited rule at words nobody would ever receive. A new rule can still change its trigger
    // without JavaScript, so a null trigger offers the templates of both triggers in labelled
    // groups and the service refuses a mismatch. An existing rule keeps its trigger, so only that
    // trigger's templates are offered. When editing a rule whose current template is missing or
    // unpublished, its key is still included (labelled accordingly) so the form round-trips
    // without silently switching to a different template.
    private async Task<(IReadOnlyList<SelectListItem> Options, bool HasPublished)> BuildTemplateOptionsAsync(
        string? currentKey, string? trigger, CancellationToken cancellationToken)
    {
        var all = await templates.GetAllAsync(cancellationToken);
        var options = new List<SelectListItem> { new("Select a template", "") };

        var groups = new Dictionary<string, SelectListGroup>
        {
            [EmailTemplateTriggers.PagePublished] = new() { Name = "Page published" },
            [EmailTemplateTriggers.ListJoined] = new() { Name = "Someone joins a mailing list" }
        };
        var offered = trigger is null
            ? new[] { EmailTemplateTriggers.PagePublished, EmailTemplateTriggers.ListJoined }
            : new[] { trigger };

        var published = all
            .Where(t => t.PublishedVersion is not null && offered.Contains(t.Trigger))
            .OrderBy(t => t.Trigger == EmailTemplateTriggers.PagePublished ? 0 : 1)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new SelectListItem($"{t.Name} (version {t.PublishedVersion})", t.Key)
            {
                Group = trigger is null ? groups[t.Trigger] : null
            })
            .ToList();
        options.AddRange(published);

        if (currentKey is not null && options.All(o => o.Value != currentKey))
        {
            options.Add(new SelectListItem($"{currentKey} — not published", currentKey));
        }

        return (options, published.Count > 0);
    }
}
