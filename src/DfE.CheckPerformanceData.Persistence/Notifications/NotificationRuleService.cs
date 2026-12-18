using System.Text.RegularExpressions;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Which pages offer "publish and notify", and with which template.
//
// Reading (GetAll/Get/Resolve) and writing (Create/Update/SetEnabled/Delete) live on the one
// interface rather than a separate resolver: this is one small table, and the publish path needs
// exactly the same "is this rule usable right now" logic the admin list already computes.
public sealed class NotificationRuleService(
    IPortalDbContext dbContext,
    IEmailTemplateService templates,
    TimeProvider? clock = null) : INotificationRuleService
{
    private readonly IEmailTemplateService _templates = templates;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<IReadOnlyList<NotificationRuleView>> GetAllAsync(CancellationToken ct = default)
    {
        var rules = await dbContext.NotificationRules.ToListAsync(ct);
        return await BuildViewsAsync(rules, ct);
    }

    public async Task<AdminListPage<NotificationRuleView>> GetPageAsync(
        int page, int pageSize, CancellationToken ct = default)
    {
        var rules = await dbContext.NotificationRules
            .OrderBy(r => r.ScopePathPrefix).ThenBy(r => r.Name.ToLower()).ThenBy(r => r.Id)
            .ToAdminPageAsync(page, pageSize, ct);
        var views = await BuildViewsAsync(rules.Items, ct, keepOrder: true);
        return new AdminListPage<NotificationRuleView>(views, rules.Total, rules.Page, rules.PageSize);
    }

    public async Task<RuleTemplateChoices> GetTemplateChoicesAsync(
        string? currentKey, string? trigger, CancellationToken ct = default) =>
        NotificationRuleChoices.Templates(await _templates.GetAllAsync(ct), currentKey, trigger);

    public async Task<IReadOnlyList<RuleListChoice>> GetListChoicesAsync(
        string? storedKey, CancellationToken ct = default)
    {
        // Names only: the list admin page counts members, which a dropdown does not need.
        var names = await dbContext.MailingLists
            .AsNoTracking()
            .Select(l => new MailingListName(l.Key, l.Name))
            .ToListAsync(ct);
        return NotificationRuleChoices.Lists(names, storedKey);
    }

    public async Task<NotificationRuleView?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var rule = await dbContext.NotificationRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return null;
        return (await BuildViewsAsync([rule], ct)).Single();
    }

    public async Task<NotificationRuleSaveResult> CreateAsync(
        NotificationRuleInput input, string? userId, CancellationToken ct = default)
    {
        var trigger = string.IsNullOrWhiteSpace(input.Trigger)
            ? EmailTemplateTriggers.PagePublished
            : input.Trigger.Trim();
        if (trigger is not (EmailTemplateTriggers.PagePublished or EmailTemplateTriggers.ListJoined))
        {
            return new NotificationRuleSaveResult
            {
                Errors = [new(nameof(NotificationRuleInput.Trigger), "Select when the rule applies")]
            };
        }

        return await InTemplateTransactionAsync(() => CreateUnderLockAsync(input, trigger, userId, ct), ct);
    }

    private async Task<NotificationRuleSaveResult> CreateUnderLockAsync(
        NotificationRuleInput input, string trigger, string? userId, CancellationToken ct)
    {
        var (errors, normalisedScope, listKey, template) =
            await ValidateAsync(input, trigger, existingId: null, ct);
        if (errors.Count > 0) return new NotificationRuleSaveResult { Errors = errors };
        if (await TemplateArchivedErrorAsync(template!.Key, ct) is { } archived) return archived;

        var now = _clock.GetUtcNow().UtcDateTime;
        var baseSlug = Slugify(input.Name!);
        var rule = new NotificationRule
        {
            Id = Guid.NewGuid(),
            Key = await UniqueKeyAsync(baseSlug, ct),
            Name = input.Name!.Trim(),
            Trigger = trigger,
            ScopePathPrefix = normalisedScope!,
            ScopeListKey = listKey,
            EmailTemplateKey = template!.Key,
            Audience = trigger == EmailTemplateTriggers.ListJoined
                ? NotificationRuleAudiences.TriggeringSubscriber
                : NotificationRuleAudiences.PageWatchers,
            IsEnabled = input.IsEnabled,
            CreatedAtUtc = now,
            CreatedBy = userId,
            UpdatedAtUtc = now,
            UpdatedBy = userId
        };

        dbContext.NotificationRules.Add(rule);
        var saveErrors = await TrySaveAsync(rule, baseSlug, ct);
        return saveErrors.Count > 0
            ? new NotificationRuleSaveResult { Errors = saveErrors }
            : new NotificationRuleSaveResult { Id = rule.Id };
    }

    public Task<NotificationRuleSaveResult> UpdateAsync(
        Guid id, NotificationRuleInput input, string? userId, uint? expectedVersion = null,
        CancellationToken ct = default) =>
        InTemplateTransactionAsync(() => UpdateUnderLockAsync(id, input, userId, expectedVersion, ct), ct);

    private async Task<NotificationRuleSaveResult> UpdateUnderLockAsync(
        Guid id, NotificationRuleInput input, string? userId, uint? expectedVersion, CancellationToken ct)
    {
        var rule = await dbContext.NotificationRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return new NotificationRuleSaveResult();
        RowVersion.Expect(dbContext, rule, expectedVersion);

        var (errors, normalisedScope, listKey, template) =
            await ValidateAsync(input, rule.Trigger, existingId: id, ct);
        if (errors.Count > 0) return new NotificationRuleSaveResult { Errors = errors };
        if (await TemplateArchivedErrorAsync(template!.Key, ct) is { } archived) return archived;

        // Key, Trigger and Audience are immutable: the key is what the send history and any
        // in-flight sends refer to, and the trigger decides what the scope and audience mean.
        rule.Name = input.Name!.Trim();
        rule.ScopePathPrefix = normalisedScope!;
        rule.ScopeListKey = listKey;
        rule.EmailTemplateKey = template!.Key;
        rule.IsEnabled = input.IsEnabled;
        rule.UpdatedAtUtc = _clock.GetUtcNow().UtcDateTime;
        rule.UpdatedBy = userId;

        var saveErrors = await TrySaveAsync(rule, baseSlugForKeyRetry: null, ct);
        return saveErrors.Count > 0
            ? new NotificationRuleSaveResult { Errors = saveErrors }
            : new NotificationRuleSaveResult { Id = rule.Id };
    }

    // A rule save and a template archive each check the other: the archive refuses a template a
    // rule uses, and the save refuses an archived template. Run in one transaction, so the lock
    // the save takes on the template row lasts until the rule is committed.
    private async Task<NotificationRuleSaveResult> InTemplateTransactionAsync(
        Func<Task<NotificationRuleSaveResult>> save, CancellationToken ct)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared inside the delegate, so a retried transaction starts clean.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();
            return await save();
        }, ct);
    }

    // FOR SHARE on the template row conflicts with the lock an archive takes on it
    // (EmailTemplateService.LockTemplateAsync), so an archive in flight is waited for and its result
    // seen, and an archive that starts later waits for this rule and then refuses. Null when the
    // template is still live.
    private async Task<NotificationRuleSaveResult?> TemplateArchivedErrorAsync(string templateKey, CancellationToken ct)
    {
        var live = await dbContext.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM email_templates
            WHERE key = {templateKey} AND archived_at_utc IS NULL
            FOR SHARE
            """).ToListAsync(ct);
        return live.Count > 0
            ? null
            : new NotificationRuleSaveResult
            {
                Errors = [new(nameof(NotificationRuleInput.EmailTemplateKey),
                    "This email template has just been archived. Select another email template")]
            };
    }

    public async Task<NotificationRuleSaveResult> SetEnabledAsync(
        Guid id, bool enabled, string? userId, uint? expectedVersion = null, CancellationToken ct = default)
    {
        var rule = await dbContext.NotificationRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return new NotificationRuleSaveResult();
        RowVersion.Expect(dbContext, rule, expectedVersion);

        // Already in the requested state: no save, no audit row, no error.
        if (rule.IsEnabled == enabled) return new NotificationRuleSaveResult { Id = rule.Id };

        if (enabled)
        {
            // A broken template does not block turning on — the rule will simply show red in the
            // list, which is the feedback an administrator needs. Only a scope clash is refused.
            var conflict = await FindScopeConflictAsync(
                rule.Trigger, rule.ScopePathPrefix, rule.ScopeListKey, id, ct);
            if (conflict is not null)
            {
                return new NotificationRuleSaveResult
                {
                    Errors = [new(rule.Trigger == EmailTemplateTriggers.ListJoined
                        ? nameof(NotificationRuleInput.ScopeListKey)
                        : nameof(NotificationRuleInput.ScopePathPrefix), conflict)]
                };
            }
        }

        rule.IsEnabled = enabled;
        rule.UpdatedAtUtc = _clock.GetUtcNow().UtcDateTime;
        rule.UpdatedBy = userId;
        var saveErrors = await TrySaveAsync(rule, baseSlugForKeyRetry: null, ct);
        return saveErrors.Count > 0
            ? new NotificationRuleSaveResult { Errors = saveErrors }
            : new NotificationRuleSaveResult { Id = rule.Id };
    }

    public async Task<bool> DeleteAsync(Guid id, uint? expectedVersion = null, CancellationToken ct = default)
    {
        var rule = await dbContext.NotificationRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return false;
        RowVersion.Expect(dbContext, rule, expectedVersion);

        // Load-and-Remove rather than ExecuteDelete: the automatic SaveChanges audit only sees
        // tracked entities, and a rule deletion is exactly the kind of action that must be audited.
        dbContext.NotificationRules.Remove(rule);
        await RowVersion.SaveAsync(dbContext, ct);
        return true;
    }

    public async Task<ResolvedNotificationRule?> ResolveForPagePublishAsync(
        string pagePath, CancellationToken ct = default)
    {
        var rules = await dbContext.NotificationRules
            .Where(r => r.Trigger == EmailTemplateTriggers.PagePublished && r.IsEnabled)
            .ToListAsync(ct);
        if (rules.Count == 0) return null;

        var templates = (await _templates.GetAllAsync(ct)).ToDictionary(t => t.Key, StringComparer.Ordinal);

        // A rule whose template is missing, unpublished or for another trigger is treated as
        // absent rather than as an error here — a broader enabled rule may still cover the page.
        // That is the literal reading of "skipped at publish time": the administrator sees the
        // problem on the list, not a failed send.
        var candidates = rules
            .Select(r => (Rule: r, Template: templates.GetValueOrDefault(r.EmailTemplateKey)))
            .Where(x => x.Template is { PublishedVersion: not null }
                     && x.Template.Trigger == EmailTemplateTriggers.PagePublished)
            .Where(x => NotificationRuleScope.Covers(x.Rule.ScopePathPrefix, pagePath))
            .ToList();
        if (candidates.Count == 0) return null;

        // Most specific prefix wins. Two enabled rules can never share a scope (enforced at save
        // and by the database), so there is no tie to break.
        var winner = candidates
            .OrderByDescending(x => (NotificationRuleScope.Normalise(x.Rule.ScopePathPrefix) ?? string.Empty).Length)
            .First();

        return await ToResolvedAsync(winner.Rule, winner.Template!, ct);
    }

    public async Task<ResolvedNotificationRule?> ResolveForListJoinAsync(
        string listKey, CancellationToken ct = default)
    {
        var key = (listKey ?? string.Empty).Trim().ToLowerInvariant();
        var rules = await dbContext.NotificationRules
            .Where(r => r.Trigger == EmailTemplateTriggers.ListJoined && r.IsEnabled
                     && (r.ScopeListKey == string.Empty || r.ScopeListKey == key))
            .ToListAsync(ct);
        if (rules.Count == 0) return null;

        var templates = (await _templates.GetAllAsync(ct)).ToDictionary(t => t.Key, StringComparer.Ordinal);

        // As for a page publish: a rule with an unusable template counts as absent, so a broken
        // list rule falls back to the every-list rule instead of silencing the welcome.
        var winner = rules
            .Select(r => (Rule: r, Template: templates.GetValueOrDefault(r.EmailTemplateKey)))
            .Where(x => x.Template is { PublishedVersion: not null }
                     && x.Template.Trigger == EmailTemplateTriggers.ListJoined)
            .OrderByDescending(x => x.Rule.ScopeListKey.Length)
            .FirstOrDefault();
        if (winner.Template is null) return null;

        return await ToResolvedAsync(winner.Rule, winner.Template, ct);
    }

    private async Task<ResolvedNotificationRule?> ToResolvedAsync(
        NotificationRule rule, EmailTemplateSummary template, CancellationToken ct)
    {
        var version = await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == template.Id && v.VersionId == template.PublishedVersion)
            .Select(v => new { v.Id, v.VersionId })
            .SingleOrDefaultAsync(ct);
        if (version is null) return null;

        return new ResolvedNotificationRule
        {
            RuleId = rule.Id,
            RuleKey = rule.Key,
            RuleName = rule.Name,
            TemplateId = template.Id,
            TemplateKey = template.Key,
            TemplateName = template.Name,
            TemplateVersionId = version.Id,
            TemplateVersion = version.VersionId
        };
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private async Task<(
        IReadOnlyList<KeyValuePair<string, string>> Errors,
        string? NormalisedScope,
        string ListKey,
        EmailTemplateSummary? Template)> ValidateAsync(
        NotificationRuleInput input, string trigger, Guid? existingId, CancellationToken ct)
    {
        var errors = new List<KeyValuePair<string, string>>();

        if (string.IsNullOrWhiteSpace(input.Name))
        {
            errors.Add(new(nameof(NotificationRuleInput.Name), "Enter a name for the rule"));
        }
        else if (input.Name.Trim().Length > 200)
        {
            errors.Add(new(nameof(NotificationRuleInput.Name), "Rule name must be 200 characters or fewer"));
        }

        var isListRule = trigger == EmailTemplateTriggers.ListJoined;

        // A List joined rule has no page scope and a page rule has no list scope: the unused one
        // is stored as blank so the unique index sees one value per rule.
        var normalisedScope = isListRule ? string.Empty : NotificationRuleScope.Normalise(input.ScopePathPrefix);
        if (normalisedScope is null)
        {
            errors.Add(new(nameof(NotificationRuleInput.ScopePathPrefix),
                "Enter a page path like guidance or guidance/ks4, or leave it blank to cover every page"));
        }

        var listKey = string.Empty;
        if (isListRule)
        {
            listKey = (input.ScopeListKey ?? string.Empty).Trim().ToLowerInvariant();
            if (listKey.Length > 0
                && !await dbContext.MailingLists.AnyAsync(l => l.Key == listKey, ct))
            {
                errors.Add(new(nameof(NotificationRuleInput.ScopeListKey),
                    "Select a mailing list that exists, or leave it blank to cover every list"));
            }
        }

        EmailTemplateSummary? template = null;
        if (string.IsNullOrWhiteSpace(input.EmailTemplateKey))
        {
            errors.Add(new(nameof(NotificationRuleInput.EmailTemplateKey), "Select an email template"));
        }
        else
        {
            template = await _templates.GetByKeyAsync(input.EmailTemplateKey, ct);
            if (template is null)
            {
                errors.Add(new(nameof(NotificationRuleInput.EmailTemplateKey), "Select an email template"));
            }
            else if (template.PublishedVersion is null)
            {
                errors.Add(new(nameof(NotificationRuleInput.EmailTemplateKey),
                    "Select an email template that has been published"));
            }
            else if (template.Trigger != trigger)
            {
                errors.Add(new(nameof(NotificationRuleInput.EmailTemplateKey), isListRule
                    ? "Select an email template that is used when someone joins a mailing list"
                    : "Select an email template that is used when a page is published"));
            }
        }

        if (normalisedScope is not null && input.IsEnabled)
        {
            var conflict = await FindScopeConflictAsync(trigger, normalisedScope, listKey, existingId, ct);
            if (conflict is not null && !errors.Any(e => e.Key == nameof(NotificationRuleInput.ScopeListKey)))
            {
                errors.Add(new(isListRule
                    ? nameof(NotificationRuleInput.ScopeListKey)
                    : nameof(NotificationRuleInput.ScopePathPrefix), conflict));
            }
        }

        return (errors, normalisedScope, listKey, template);
    }

    private async Task<string?> FindScopeConflictAsync(
        string trigger, string normalisedScope, string listKey, Guid? excludingId, CancellationToken ct)
    {
        var other = await dbContext.NotificationRules
            .Where(r => r.Trigger == trigger && r.IsEnabled && r.ScopePathPrefix == normalisedScope
                     && r.ScopeListKey == listKey
                     && (excludingId == null || r.Id != excludingId))
            .Select(r => r.Name)
            .FirstOrDefaultAsync(ct);

        if (other is null) return null;

        if (trigger == EmailTemplateTriggers.ListJoined)
        {
            var lists = listKey.Length == 0 ? "every mailing list" : $"the mailing list '{listKey}'";
            return $"The rule '{other}' already covers {lists}. Turn it off or change its list first";
        }

        var pages = normalisedScope.Length == 0 ? "every page" : $"pages under /{normalisedScope}";
        return $"The rule '{other}' already covers {pages}. Turn it off or change its pages first";
    }

    // Saves and turns the database's own constraints into the same friendly errors the in-service
    // checks produce — the backstop for a race between two administrators that neither one's own
    // pre-check (FindScopeConflictAsync, UniqueKeyAsync) can see, because each only queries its own
    // request's view of the table before either has committed. Empty list on success.
    //
    // baseSlugForKeyRetry is the un-suffixed slug Create derived the key from — only Create can hit
    // the key-uniqueness race, because Update and SetEnabled never change Key, so the other two
    // callers pass null and simply let that exception surface (it cannot occur for them).
    private async Task<IReadOnlyList<KeyValuePair<string, string>>> TrySaveAsync(
        NotificationRule rule, string? baseSlugForKeyRetry, CancellationToken ct)
    {
        try
        {
            await dbContext.SaveChangesAsync(ct);
            return [];
        }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.ChangeTracker.Clear();
            throw new ConcurrencyConflictException();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            ConstraintName: "ux_notification_rules_enabled_scope"
        })
        {
            DetachOrReloadFailedEntry(rule);

            // The identical message FindScopeConflictAsync itself would have given, had its own
            // pre-check run a moment later and actually seen the other side's now-committed row.
            var conflict = await FindScopeConflictAsync(
                rule.Trigger, rule.ScopePathPrefix, rule.ScopeListKey, rule.Id, ct);
            return
            [
                new(ScopeField(rule),
                    conflict ?? "Another rule was turned on for this scope at the same time. Reload the page and try again.")
            ];
        }
        catch (DbUpdateException ex) when (baseSlugForKeyRetry is not null && ex.InnerException is PostgresException
        {
            ConstraintName: "ux_notification_rules_key"
        })
        {
            // The first attempt's failed insert left its own AuditEntry tracked as Added — the
            // save that threw never reached the point of clearing it, and CollectAuditEntries does
            // not re-audit an AuditEntry that is itself being saved. Left in place, the retry below
            // would insert it as a second row, one entity id apart from the row it actually
            // describes, and naming the clashing key the row was never saved under.
            DetachTrackedAuditEntries();

            // The same recovery a same-request double-submit already gets from UniqueKeyAsync's own
            // pre-check, one race window later: pick a fresh key against what is now actually
            // committed, and retry exactly once.
            rule.Key = await UniqueKeyAsync(baseSlugForKeyRetry, ct);

            try
            {
                await dbContext.SaveChangesAsync(ct);
                return [];
            }
            catch (DbUpdateException retryEx) when (retryEx.InnerException is PostgresException
            {
                ConstraintName: "ux_notification_rules_key"
            })
            {
                DetachOrReloadFailedEntry(rule);
                return
                [
                    new(nameof(NotificationRuleInput.Name),
                        "Another rule was created with a clashing name at the same time. Reload the page and try again.")
                ];
            }
            catch (DbUpdateException retryEx) when (retryEx.InnerException is PostgresException
            {
                ConstraintName: "ux_notification_rules_enabled_scope"
            })
            {
                DetachOrReloadFailedEntry(rule);
                var conflict = await FindScopeConflictAsync(
                rule.Trigger, rule.ScopePathPrefix, rule.ScopeListKey, rule.Id, ct);
                return
                [
                    new(ScopeField(rule),
                        conflict ?? "Another rule was turned on for this scope at the same time. Reload the page and try again.")
                ];
            }
        }
    }

    private static string ScopeField(NotificationRule rule) =>
        rule.Trigger == EmailTemplateTriggers.ListJoined
            ? nameof(NotificationRuleInput.ScopeListKey)
            : nameof(NotificationRuleInput.ScopePathPrefix);

    // The first save inside a failed attempt already tracked its own AuditEntry as Added before
    // the underlying insert or update was rejected — CollectAuditEntries writes it to the tracker
    // ahead of calling the base save, so it survives that save throwing. Detaching it before a
    // retry stops that stale entry, describing a write that never happened, from being saved
    // alongside the fresh one the retry's own successful save produces.
    private void DetachTrackedAuditEntries()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<AuditEntry>().Where(e => e.State == EntityState.Added).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    // A failed save must not leave the change tracker lying about what was actually written: a
    // rejected Create's entity is detached ("Unchanged" would otherwise claim a row exists that does
    // not), and a rejected Update/SetEnabled's entity reloads from the database it actually still
    // holds, so this context's in-memory values match what is really there.
    private void DetachOrReloadFailedEntry(NotificationRule rule)
    {
        var entry = dbContext.ChangeTracker.Entries<NotificationRule>().Single(e => e.Entity == rule);
        if (entry.State == EntityState.Added)
        {
            entry.State = EntityState.Detached;
        }
        else if (entry.State == EntityState.Modified)
        {
            entry.Reload();
        }

        // The failed save's own AuditEntry survives the exception the same way the rule entry
        // does — left tracked, it would describe a write that was rejected, and would be saved
        // regardless the next time anything in this context calls SaveChangesAsync.
        DetachTrackedAuditEntries();
    }

    // keepOrder leaves the rows in the order the database gave, so that a page keeps the order
    // of the pages around it.
    private async Task<IReadOnlyList<NotificationRuleView>> BuildViewsAsync(
        IReadOnlyList<NotificationRule> rules, CancellationToken ct, bool keepOrder = false)
    {
        if (rules.Count == 0) return [];

        var templates = (await _templates.GetAllAsync(ct)).ToDictionary(t => t.Key, StringComparer.Ordinal);

        var prefixes = rules.Select(r => r.ScopePathPrefix).Where(p => p.Length > 0).Distinct().ToList();
        var existingPaths = prefixes.Count == 0
            ? []
            : await dbContext.PageNodes.Where(p => prefixes.Contains(p.Path)).Select(p => p.Path).ToListAsync(ct);
        var existingPathSet = existingPaths.ToHashSet(StringComparer.Ordinal);

        var listKeys = rules.Select(r => r.ScopeListKey).Where(k => k.Length > 0).Distinct().ToList();
        var listNames = listKeys.Count == 0
            ? new Dictionary<string, string>()
            : await dbContext.MailingLists.Where(l => listKeys.Contains(l.Key))
                .ToDictionaryAsync(l => l.Key, l => l.Name, ct);

        var views = rules
            .Select(r =>
            {
                templates.TryGetValue(r.EmailTemplateKey, out var template);

                var problem = template is null
                    ? NotificationRuleProblem.TemplateMissing
                    : template.PublishedVersion is null
                        ? NotificationRuleProblem.TemplateNotPublished
                        : template.Trigger != r.Trigger
                            ? NotificationRuleProblem.TemplateForAnotherTrigger
                            : NotificationRuleProblem.None;

                var displayName = template?.Name ?? r.EmailTemplateKey;

                return new NotificationRuleView
                {
                    Id = r.Id,
                    Key = r.Key,
                    Name = r.Name,
                    Trigger = r.Trigger,
                    ScopePathPrefix = r.ScopePathPrefix,
                    ScopeListKey = r.ScopeListKey,
                    ScopeListName = listNames.GetValueOrDefault(r.ScopeListKey),
                    EmailTemplateKey = r.EmailTemplateKey,
                    TemplateName = template?.Name,
                    TemplatePublishedVersion = template?.PublishedVersion,
                    TemplateNextScheduledVersion = template?.NextScheduledVersion,
                    TemplateNextScheduledFromUtc = template?.NextScheduledFromUtc,
                    Audience = r.Audience,
                    IsEnabled = r.IsEnabled,
                    Problem = problem,
                    ScopeHasPage = r.ScopePathPrefix.Length == 0 || existingPathSet.Contains(r.ScopePathPrefix),
                    Sentence = NotificationRuleDescriber.Describe(
                        r.Trigger, r.ScopePathPrefix, displayName, r.ScopeListKey,
                        listNames.GetValueOrDefault(r.ScopeListKey)),
                    UpdatedAtUtc = r.UpdatedAtUtc,
                    UpdatedBy = r.UpdatedBy,
                    Version = RowVersion.Of(dbContext, r)
                };
            })
            .ToList();
        return keepOrder
            ? views
            : views
                .OrderBy(v => v.ScopePathPrefix, StringComparer.Ordinal)
                .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    private async Task<string> UniqueKeyAsync(string baseSlug, CancellationToken ct)
    {
        var candidate = baseSlug;
        var suffix = 1;
        while (await dbContext.NotificationRules.AnyAsync(r => r.Key == candidate, ct))
        {
            suffix++;
            candidate = $"{baseSlug}-{suffix}";
        }
        return candidate;
    }

    private static string Slugify(string? name)
    {
        var lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var slug = Regex.Replace(lowered, "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 60) slug = slug[..60].Trim('-');
        return string.IsNullOrEmpty(slug) ? "rule" : slug;
    }
}
