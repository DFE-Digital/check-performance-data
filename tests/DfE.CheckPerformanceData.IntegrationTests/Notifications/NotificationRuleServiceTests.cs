using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The rule service: create/edit/enable/disable/delete with validation and one audit entry per
/// mutation, plus resolving which rule applies to a page at publish time. The seeded site-wide
/// "page-change" rule is present in every run of this suite (see PostgresCollection); tests that
/// need "no rule covers this page" disable every enabled PagePublished rule in their arrange step
/// and restore them in DisposeAsync, which runs even on assertion failure.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class NotificationRuleServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _ruleIds = [];
    private readonly List<Guid> _templateIds = [];
    private readonly List<Guid> _pageNodeIds = [];
    private readonly List<Guid> _listIds = [];
    private List<Guid> _disabledRuleIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();

        if (_disabledRuleIds.Count > 0)
        {
            await ctx.NotificationRules.Where(r => _disabledRuleIds.Contains(r.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsEnabled, true));
        }

        // AuditEntries is append-only at the database (a trigger rejects DELETE), matching the
        // audit log's own contract, so this class's audit rows are left in place like every other
        // suite that asserts against them.
        await ctx.NotificationRules.Where(r => _ruleIds.Contains(r.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _templateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _templateIds.Contains(t.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageNodeIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
    }

    private NotificationRuleService Sut(PortalDbContext ctx) => new(ctx, new EmailTemplateService(ctx));

    private string UniqueScope(string label) => $"rt-{label}-{Guid.NewGuid():N}"[..24];
    private string UniqueKey(string label) => $"rt-{label}-{Guid.NewGuid():N}"[..20];

    private async Task<Guid> PublishTemplateAsync(
        string? key = null, string trigger = "", string subject = "Scoped {{PageTitle}}",
        string body = "{{PageTitle}} changed. [Unsubscribe]({{UnsubscribeUrl}})")
    {
        var templateKey = key ?? UniqueKey("tpl");
        var id = Guid.NewGuid();
        _templateIds.Add(id);
        var actualTrigger = string.IsNullOrEmpty(trigger) ? EmailTemplateTriggers.PagePublished : trigger;

        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = id, Key = templateKey, Name = $"Template {templateKey}", Trigger = actualTrigger,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        // Published a minute in the past, so the version is unambiguously live when the rule
        // service (on the real clock) checks it moments later, even if the host clock steps back.
        var templates = new EmailTemplateService(
            ctx, notifySettings: null, new SteppableTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-1)));
        await templates.GetOrCreateDraftAsync(id, "admin");
        await templates.SaveDraftAsync(id, subject, body, "admin");
        await templates.PublishDraftAsync(id, "admin");

        return id;
    }

    private async Task<string> DraftOnlyTemplateAsync()
    {
        var key = UniqueKey("draft");
        var id = Guid.NewGuid();
        _templateIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = id, Key = key, Name = $"Draft {key}", Trigger = EmailTemplateTriggers.PagePublished,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(id, "admin");
        await templates.SaveDraftAsync(id, "Draft {{PageTitle}}", "Never published [link]({{UnsubscribeUrl}})", "admin");
        return key;
    }

    private async Task<Guid> AddPageAsync(string path)
    {
        var id = Guid.NewGuid();
        _pageNodeIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = path.Split('/')[^1], Path = path, Title = "Test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<List<AuditEntry>> AuditForAsync(Guid ruleId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.AuditEntries
            .Where(a => a.EntityType == "NotificationRule" && a.EntityId == ruleId.ToString())
            .ToListAsync();
    }

    // Disables every currently-enabled PagePublished rule (including the seeded one) so a test can
    // exercise "nothing covers this page". Restored in DisposeAsync.
    private async Task DisableAllEnabledRulesAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.NotificationRules
            .Where(r => r.Trigger == EmailTemplateTriggers.PagePublished && r.IsEnabled)
            .Select(r => r.Id).ToListAsync();
        await ctx.NotificationRules.Where(r => ids.Contains(r.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsEnabled, false));
        _disabledRuleIds = ids;
    }

    private NotificationRuleInput ValidInput(string? name = null, string? scope = "", Guid? templateId = null, string? templateKey = null, bool enabled = true) =>
        new()
        {
            Name = name ?? "Guidance changes",
            ScopePathPrefix = scope,
            EmailTemplateKey = templateKey,
            IsEnabled = enabled
        };

    // ── Rule save versus template archive ───────────────────────────────────

    // An archive checks that no rule uses the template, and a rule save checks that the template
    // is not archived. Each check ran before the other committed, so a rule could point at an
    // archived template. The save now waits for an archive in flight and checks again.
    [Fact]
    public async Task Create_RacingAnArchiveOfItsTemplate_IsRefused()
    {
        var templateKey = UniqueKey("arc");
        var templateId = await PublishTemplateAsync(templateKey);
        await using var archive = await UncommittedChange.ArchiveTemplateAsync(fixture.ConnectionString, templateId);
        await using var ctx = fixture.CreateContext();

        var result = await archive.CommitWhileRunningAsync(() => Sut(ctx).CreateAsync(
            ValidInput(scope: UniqueScope("arc"), templateKey: templateKey), "admin"));

        if (result.Id is { } id) _ruleIds.Add(id);
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.EmailTemplateKey));
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationRules.AnyAsync(r => r.EmailTemplateKey == templateKey));
    }

    [Fact]
    public async Task Update_RacingAnArchiveOfItsNewTemplate_IsRefused()
    {
        var firstKey = UniqueKey("one");
        await PublishTemplateAsync(firstKey);
        var secondKey = UniqueKey("two");
        var secondId = await PublishTemplateAsync(secondKey);
        var scope = UniqueScope("arcu");
        Guid ruleId;
        await using (var create = fixture.CreateContext())
        {
            ruleId = (await Sut(create).CreateAsync(ValidInput(scope: scope, templateKey: firstKey), "admin")).Id!.Value;
            _ruleIds.Add(ruleId);
        }

        await using var archive = await UncommittedChange.ArchiveTemplateAsync(fixture.ConnectionString, secondId);
        await using var ctx = fixture.CreateContext();

        var result = await archive.CommitWhileRunningAsync(() => Sut(ctx).UpdateAsync(
            ruleId, ValidInput(scope: scope, templateKey: secondKey), "admin"));

        Assert.False(result.Succeeded);
        await using var verify = fixture.CreateContext();
        Assert.Equal(firstKey, (await verify.NotificationRules.SingleAsync(r => r.Id == ruleId)).EmailTemplateKey);
    }

    // ── Create ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_ValidRule_PersistsItWithTheFixedTriggerAndAudience()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("a");
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "Guidance changes", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        Assert.True(result.Succeeded);
        _ruleIds.Add(result.Id!.Value);

        var row = await ctx.NotificationRules.SingleAsync(r => r.Id == result.Id);
        Assert.Equal(EmailTemplateTriggers.PagePublished, row.Trigger);
        Assert.Equal(NotificationRuleAudiences.PageWatchers, row.Audience);
        Assert.Equal(scope, row.ScopePathPrefix);
        Assert.Equal("admin", row.CreatedBy);
    }

    [Fact]
    public async Task Create_WritesExactlyOneInsertAuditEntry()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "Audit rule", ScopePathPrefix = UniqueScope("b"), EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(result.Id!.Value);

        var audit = await AuditForAsync(result.Id!.Value);
        var entry = Assert.Single(audit);
        Assert.Equal("Insert", entry.Action);
    }

    [Fact]
    public async Task Create_DerivesTheKeyFromTheName()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();

        var name = $"Rule name {Guid.NewGuid():N}"[..20];
        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = name, ScopePathPrefix = UniqueScope("c"), EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(result.Id!.Value);

        var row = await ctx.NotificationRules.SingleAsync(r => r.Id == result.Id);
        var expectedSlug = System.Text.RegularExpressions.Regex
            .Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        Assert.Equal(expectedSlug, row.Key);
    }

    [Fact]
    public async Task Create_SuffixesTheKeyOnCollision()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var name = $"Collide {Guid.NewGuid():N}"[..16];
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.CreateAsync(
            new NotificationRuleInput { Name = name, ScopePathPrefix = UniqueScope("d1"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(first.Id!.Value);
        var second = await sut.CreateAsync(
            new NotificationRuleInput { Name = name, ScopePathPrefix = UniqueScope("d2"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(second.Id!.Value);

        var firstRow = await ctx.NotificationRules.SingleAsync(r => r.Id == first.Id);
        var secondRow = await ctx.NotificationRules.SingleAsync(r => r.Id == second.Id);
        Assert.Equal(secondRow.Key, firstRow.Key + "-2");
    }

    [Fact]
    public async Task Create_BlankName_IsRejectedAndNothingPersists()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "  ", ScopePathPrefix = UniqueScope("e"), EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");

        Assert.False(result.Succeeded);
        Assert.Null(result.Id);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.Name));
    }

    [Fact]
    public async Task Create_MalformedPrefix_IsRejected()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "Bad scope", ScopePathPrefix = "guid ance", EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.ScopePathPrefix));
    }

    [Fact]
    public async Task Create_NoTemplateSelected_IsRejected()
    {
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "No template", ScopePathPrefix = UniqueScope("f"), EmailTemplateKey = null, IsEnabled = false },
            "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.EmailTemplateKey));
    }

    [Fact]
    public async Task Create_TemplateWithNoPublishedVersion_IsRejected()
    {
        var key = await DraftOnlyTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "Unpublished template", ScopePathPrefix = UniqueScope("g"), EmailTemplateKey = key, IsEnabled = false },
            "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.EmailTemplateKey)
            && e.Value.Contains("published", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Create_TemplateForAnotherTrigger_IsRejected()
    {
        var key = UniqueKey("wrongtrig");
        await PublishTemplateAsync(
            key, trigger: EmailTemplateTriggers.ListSignupConfirmation,
            subject: "Confirm {{ListName}}",
            body: "[Confirm]({{ConfirmUrl}})");
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = "Wrong trigger", ScopePathPrefix = UniqueScope("h"), EmailTemplateKey = key, IsEnabled = false },
            "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.EmailTemplateKey));
    }

    [Fact]
    public async Task Create_SecondEnabledRuleForTheSameScope_IsRejectedNamingTheFirst()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("i");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.CreateAsync(
            new NotificationRuleInput { Name = "First rule", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(first.Id!.Value);

        var second = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Second rule", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");

        Assert.False(second.Succeeded);
        Assert.Null(second.Id);
        Assert.Contains(second.Errors, e => e.Value.Contains("First rule", StringComparison.Ordinal));
        Assert.False(await ctx.NotificationRules.AnyAsync(r => r.Name == "Second rule"));
    }

    [Fact]
    public async Task Create_SecondRuleForTheSameScope_IsAllowedWhenDisabled()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("j");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.CreateAsync(
            new NotificationRuleInput { Name = "First", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(first.Id!.Value);

        var second = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Second", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        Assert.True(second.Succeeded);
        _ruleIds.Add(second.Id!.Value);
    }

    // ── Update ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Update_ChangesNameScopeTemplateAndEnabled_ButNotKey()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var otherTemplateKey = UniqueKey("t2");
        await PublishTemplateAsync(otherTemplateKey);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var created = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Original", ScopePathPrefix = UniqueScope("k1"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(created.Id!.Value);
        var originalKey = (await ctx.NotificationRules.SingleAsync(r => r.Id == created.Id)).Key;

        var newScope = UniqueScope("k2");
        var updated = await sut.UpdateAsync(created.Id!.Value,
            new NotificationRuleInput { Name = "Renamed", ScopePathPrefix = newScope, EmailTemplateKey = otherTemplateKey, IsEnabled = true },
            "admin2");
        Assert.True(updated.Succeeded);

        var row = await ctx.NotificationRules.SingleAsync(r => r.Id == created.Id);
        Assert.Equal(originalKey, row.Key);
        Assert.Equal("Renamed", row.Name);
        Assert.Equal(newScope, row.ScopePathPrefix);
        Assert.Equal(otherTemplateKey, row.EmailTemplateKey);
        Assert.True(row.IsEnabled);
        Assert.Equal("admin2", row.UpdatedBy);
    }

    [Fact]
    public async Task Update_WritesExactlyOneUpdateAuditEntry()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var created = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Original", ScopePathPrefix = UniqueScope("l"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(created.Id!.Value);

        await sut.UpdateAsync(created.Id!.Value,
            new NotificationRuleInput { Name = "Changed", ScopePathPrefix = UniqueScope("l2"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");

        var audit = await AuditForAsync(created.Id!.Value);
        Assert.Single(audit, a => a.Action == "Update");
    }

    [Fact]
    public async Task Update_UnknownId_ReturnsNoIdAndNoErrors()
    {
        await using var ctx = fixture.CreateContext();
        var result = await Sut(ctx).UpdateAsync(Guid.NewGuid(),
            new NotificationRuleInput { Name = "X", ScopePathPrefix = "", EmailTemplateKey = "x", IsEnabled = false },
            "admin");

        Assert.Null(result.Id);
        Assert.Empty(result.Errors);
    }

    // ── SetEnabled ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SetEnabled_Off_WritesOneUpdateAuditNamingIsEnabled()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var created = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Toggle", ScopePathPrefix = UniqueScope("m"), EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(created.Id!.Value);

        var result = await sut.SetEnabledAsync(created.Id!.Value, false, "admin");
        Assert.True(result.Succeeded);

        var audit = await AuditForAsync(created.Id!.Value);
        var update = Assert.Single(audit, a => a.Action == "Update");
        Assert.Contains("IsEnabled", update.ChangedColumns);
    }

    [Fact]
    public async Task SetEnabled_On_ConflictingScope_IsRefusedAndWritesNoAudit()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("n");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var enabled = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Enabled one", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(enabled.Id!.Value);
        var disabled = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Disabled one", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(disabled.Id!.Value);

        var result = await sut.SetEnabledAsync(disabled.Id!.Value, true, "admin");

        Assert.False(result.Succeeded);
        var audit = await AuditForAsync(disabled.Id!.Value);
        Assert.Single(audit); // only the original Insert
    }

    [Fact]
    public async Task SetEnabled_On_RuleWithUnpublishedTemplate_IsAllowed()
    {
        var key = await DraftOnlyTemplateAsync();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = Guid.NewGuid(), Key = UniqueKey("broken"), Name = "Broken",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = UniqueScope("o"),
            EmailTemplateKey = key, Audience = NotificationRuleAudiences.PageWatchers, IsEnabled = false,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var ruleId = await ctx.NotificationRules.Where(r => r.EmailTemplateKey == key).Select(r => r.Id).SingleAsync();
        _ruleIds.Add(ruleId);

        var result = await Sut(ctx).SetEnabledAsync(ruleId, true, "admin");
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task SetEnabled_AlreadyInThatState_WritesNoAudit()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var created = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Steady", ScopePathPrefix = UniqueScope("p"), EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(created.Id!.Value);

        await sut.SetEnabledAsync(created.Id!.Value, true, "admin");

        var audit = await AuditForAsync(created.Id!.Value);
        Assert.Single(audit); // only the Insert; the no-op enable wrote nothing
    }

    // ── Save-time races (the backstop behind the in-service pre-checks) ───────

    [Fact]
    public async Task SetEnabled_On_RaceForTheSameScope_TheLoserGetsAFriendlyErrorNotAnException()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("race-enable");
        await using var seedCtx = fixture.CreateContext();
        var seedSut = Sut(seedCtx);

        var mine = await seedSut.CreateAsync(
            new NotificationRuleInput { Name = "Race loser", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(mine.Id!.Value);

        // Forces the exact interleaving the in-service pre-check cannot see, the same way the
        // key-race test below does: a raw connection enables another rule for the same trigger and
        // scope and holds it uncommitted, so SetEnabledAsync's own save blocks on the not-yet-
        // committed partial unique index entry. Two real concurrent calls to SetEnabledAsync would
        // not reliably land here — whichever commits first, the other's own FindScopeConflictAsync
        // pre-check can equally see the committed row and refuse it there instead, without ever
        // reaching TrySaveAsync's catch at all.
        var otherRuleId = Guid.NewGuid();
        _ruleIds.Add(otherRuleId);
        await using var rawConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await rawConnection.OpenAsync();
        await using var rawTx = await rawConnection.BeginTransactionAsync();
        await using (var insert = new Npgsql.NpgsqlCommand(
            """
            INSERT INTO notification_rules
                (id, key, name, trigger, scope_path_prefix, email_template_key, audience, is_enabled,
                 created_at_utc, updated_at_utc)
            VALUES
                (@id, @key, 'Other session', 'PagePublished', @scope, @template, 'PageWatchers', true,
                 now(), now())
            """,
            rawConnection, rawTx))
        {
            insert.Parameters.AddWithValue("id", otherRuleId);
            insert.Parameters.AddWithValue("key", UniqueKey("race-enable-other"));
            insert.Parameters.AddWithValue("scope", scope);
            insert.Parameters.AddWithValue("template", templateKey);
            await insert.ExecuteNonQueryAsync();
        }

        await using var ctx = fixture.CreateContext();
        var setEnabledTask = Sut(ctx).SetEnabledAsync(mine.Id!.Value, true, "admin");

        // Polls for the UPDATE to actually be waiting on the raw session's uncommitted row, rather
        // than trusting a fixed delay to have been long enough.
        var sawBlocked = false;
        for (var i = 0; i < 50 && !sawBlocked; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%notification_rules%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting > 0) { sawBlocked = true; break; }
            if (setEnabledTask.IsCompleted) break;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.True(sawBlocked, "SetEnabledAsync's update should have blocked on the uncommitted row");
        Assert.False(setEnabledTask.IsCompleted, "SetEnabledAsync should still be blocked on the uncommitted row");

        await rawTx.CommitAsync();

        var result = await setEnabledTask;

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e =>
            e.Key == nameof(NotificationRuleInput.ScopePathPrefix)
            && e.Value.Contains("already covers", StringComparison.Ordinal));

        // The losing context's own tracked entity must not be left lying about what was actually
        // written: reloaded from the database rather than forced to "Unchanged" against the
        // in-memory IsEnabled=true that failed to save.
        var entry = ctx.ChangeTracker.Entries<NotificationRule>().Single(e => e.Entity.Id == mine.Id!.Value);
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.False(entry.Entity.IsEnabled);

        await using var verify = fixture.CreateContext();
        var enabledCount = await verify.NotificationRules
            .CountAsync(r => (r.Id == mine.Id || r.Id == otherRuleId) && r.IsEnabled);
        Assert.Equal(1, enabledCount);
    }

    [Fact]
    public async Task Create_RaceForTheSameDerivedKey_SucceedsWithAFreshKeyNotAnException()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var name = $"Race name {Guid.NewGuid():N}"[..20];
        var slug = System.Text.RegularExpressions.Regex
            .Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

        // Forces the exact interleaving CreateAsync's own UniqueKeyAsync pre-check cannot see: a
        // raw connection inserts the same derived key on another session and holds it uncommitted,
        // so CreateAsync's own pre-check (running after this insert but before it commits) does not
        // see it under READ COMMITTED and independently believes that key is free. Its own insert
        // then blocks on the not-yet-committed unique index entry; only once the other session
        // commits does the real ux_notification_rules_key violation land on CreateAsync's save —
        // reproducing a genuine race rather than one that never actually interleaved.
        var otherRuleId = Guid.NewGuid();
        _ruleIds.Add(otherRuleId);
        await using var rawConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await rawConnection.OpenAsync();
        await using var rawTx = await rawConnection.BeginTransactionAsync();
        await using (var insert = new Npgsql.NpgsqlCommand(
            """
            INSERT INTO notification_rules
                (id, key, name, trigger, scope_path_prefix, email_template_key, audience, is_enabled,
                 created_at_utc, updated_at_utc)
            VALUES
                (@id, @key, 'Other session', 'PagePublished', @scope, @template, 'PageWatchers', false,
                 now(), now())
            """,
            rawConnection, rawTx))
        {
            insert.Parameters.AddWithValue("id", otherRuleId);
            insert.Parameters.AddWithValue("key", slug);
            insert.Parameters.AddWithValue("scope", UniqueScope("race-key-other"));
            insert.Parameters.AddWithValue("template", templateKey);
            await insert.ExecuteNonQueryAsync();
        }

        await using var ctx = fixture.CreateContext();
        var createTask = Sut(ctx).CreateAsync(
            new NotificationRuleInput { Name = name, ScopePathPrefix = UniqueScope("race-key-mine"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");

        // Polls for CreateAsync's own INSERT to actually be waiting on the raw session's uncommitted
        // key, rather than trusting a fixed delay to have been long enough — this is the same
        // condition the INSERT statement itself blocks on, observed directly rather than guessed at.
        var sawBlocked = false;
        for (var i = 0; i < 50 && !sawBlocked; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%notification_rules%'",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting > 0) { sawBlocked = true; break; }
            if (createTask.IsCompleted) break;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.True(sawBlocked, "CreateAsync's insert should have blocked on the uncommitted key");
        Assert.False(createTask.IsCompleted, "CreateAsync should still be blocked on the uncommitted key");

        await rawTx.CommitAsync();

        var result = await createTask;

        Assert.True(result.Succeeded, result.Errors.Count > 0 ? result.Errors[0].Value : "create failed silently");
        _ruleIds.Add(result.Id!.Value);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationRules.SingleAsync(r => r.Id == result.Id);
        Assert.NotEqual(slug, row.Key);

        // The failed first attempt's own audit must not survive the retry — one Insert row for
        // this rule, describing the key it was actually saved under, not the one that lost the
        // race.
        var audits = await AuditForAsync(result.Id!.Value);
        var audit = Assert.Single(audits);
        Assert.Equal("Insert", audit.Action);
        Assert.Contains(row.Key, audit.NewValues ?? string.Empty);
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Delete_RemovesTheRowAndWritesOneDeleteAuditEntry()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var created = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Doomed", ScopePathPrefix = UniqueScope("q"), EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");

        var deleted = await sut.DeleteAsync(created.Id!.Value);
        Assert.True(deleted);
        Assert.False(await ctx.NotificationRules.AnyAsync(r => r.Id == created.Id));

        var audit = await AuditForAsync(created.Id!.Value);
        Assert.Single(audit, a => a.Action == "Delete");
        _ruleIds.Add(created.Id!.Value); // for audit cleanup only; row itself is already gone
    }

    [Fact]
    public async Task Delete_UnknownId_ReturnsFalse()
    {
        await using var ctx = fixture.CreateContext();
        Assert.False(await Sut(ctx).DeleteAsync(Guid.NewGuid()));
    }

    // ── GetAll / Get ────────────────────────────────────────────────────────

    [Fact]
    public async Task GetAll_RuleWhoseTemplateDoesNotExist_ReportsTemplateMissing()
    {
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = Guid.NewGuid(), Key = UniqueKey("miss"), Name = "Missing template",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = UniqueScope("r"),
            EmailTemplateKey = "no-such-template-key", Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var ruleId = await ctx.NotificationRules.Where(r => r.EmailTemplateKey == "no-such-template-key").Select(r => r.Id).SingleAsync();
        _ruleIds.Add(ruleId);

        var all = await Sut(ctx).GetAllAsync();
        var view = all.Single(r => r.Id == ruleId);
        Assert.Equal(NotificationRuleProblem.TemplateMissing, view.Problem);
        Assert.False(view.IsEffective);
        Assert.NotEmpty(view.Sentence);
    }

    [Fact]
    public async Task GetAll_RuleWhoseTemplateIsUnpublished_ReportsTemplateNotPublished()
    {
        var key = await DraftOnlyTemplateAsync();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = Guid.NewGuid(), Key = UniqueKey("unpub"), Name = "Unpublished",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = UniqueScope("s"),
            EmailTemplateKey = key, Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var ruleId = await ctx.NotificationRules.Where(r => r.EmailTemplateKey == key).Select(r => r.Id).SingleAsync();
        _ruleIds.Add(ruleId);

        var view = (await Sut(ctx).GetAllAsync()).Single(r => r.Id == ruleId);
        Assert.Equal(NotificationRuleProblem.TemplateNotPublished, view.Problem);
        Assert.False(view.IsEffective);
    }

    [Fact]
    public async Task GetAll_RuleWhoseTemplateIsForAnotherTrigger_ReportsIt()
    {
        var key = UniqueKey("wrongtrig2");
        await PublishTemplateAsync(
            key, trigger: EmailTemplateTriggers.ListSignupConfirmation,
            subject: "Confirm {{ListName}}", body: "[Confirm]({{ConfirmUrl}})");
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = Guid.NewGuid(), Key = UniqueKey("wrongtrigrule"), Name = "Wrong trigger",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = UniqueScope("t2"),
            EmailTemplateKey = key, Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var ruleId = await ctx.NotificationRules.Where(r => r.EmailTemplateKey == key).Select(r => r.Id).SingleAsync();
        _ruleIds.Add(ruleId);

        var view = (await Sut(ctx).GetAllAsync()).Single(r => r.Id == ruleId);
        Assert.Equal(NotificationRuleProblem.TemplateForAnotherTrigger, view.Problem);
    }

    [Fact]
    public async Task GetAll_FlagsAScopeWithNoPage()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var pagePath = UniqueScope("realpage");
        await AddPageAsync(pagePath);
        var missingPath = UniqueScope("nopage");

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var withPage = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Has page", ScopePathPrefix = pagePath, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(withPage.Id!.Value);
        var withoutPage = await sut.CreateAsync(
            new NotificationRuleInput { Name = "No page", ScopePathPrefix = missingPath, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(withoutPage.Id!.Value);

        var all = await sut.GetAllAsync();
        Assert.True(all.Single(r => r.Id == withPage.Id).ScopeHasPage);
        Assert.False(all.Single(r => r.Id == withoutPage.Id).ScopeHasPage);
    }

    [Fact]
    public async Task GetAll_OrdersSiteWideFirstThenByName()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("order");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var zebra = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Zebra scoped", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(zebra.Id!.Value);
        var apple = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Apple site-wide", ScopePathPrefix = "", EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(apple.Id!.Value);

        var all = await sut.GetAllAsync();
        var ordered = all.Where(r => r.Id == zebra.Id || r.Id == apple.Id).ToList();

        // Empty scope sorts first (ordinal "" < any non-empty string), then alphabetically by name
        // within a scope — so a site-wide rule always leads the list regardless of its name.
        Assert.Equal([apple.Id!.Value, zebra.Id!.Value], ordered.Select(r => r.Id));
    }

    // ── Resolution ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Resolve_PrefersTheMostSpecificPrefix()
    {
        var broadKey = UniqueKey("broad");
        await PublishTemplateAsync(broadKey);
        var narrowKey = UniqueKey("narrow");
        await PublishTemplateAsync(narrowKey);
        var broadScope = UniqueScope("res-a");
        var narrowScope = $"{broadScope}/b";

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var broad = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Broad", ScopePathPrefix = broadScope, EmailTemplateKey = broadKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(broad.Id!.Value);
        var narrow = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Narrow", ScopePathPrefix = narrowScope, EmailTemplateKey = narrowKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(narrow.Id!.Value);

        var deep = await sut.ResolveForPagePublishAsync($"{narrowScope}/c");
        Assert.Equal(narrowKey, deep!.TemplateKey);

        var shallow = await sut.ResolveForPagePublishAsync($"{broadScope}/x");
        Assert.Equal(broadKey, shallow!.TemplateKey);
    }

    [Fact]
    public async Task Resolve_MatchesWholeSegmentsOnly()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("res-b");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Segment", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var resolved = await sut.ResolveForPagePublishAsync($"{scope}xyz");
        Assert.NotEqual(templateKey, resolved?.TemplateKey);
    }

    [Fact]
    public async Task Resolve_IgnoresDisabledRules()
    {
        var templateKey = UniqueKey("t");
        await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("res-c");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Disabled", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = false },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var resolved = await sut.ResolveForPagePublishAsync(scope);
        Assert.NotEqual(templateKey, resolved?.TemplateKey);
    }

    [Fact]
    public async Task Resolve_SkipsARuleWhoseTemplateIsUnpublished_AndFallsBackToABroaderOne()
    {
        var broadKey = UniqueKey("broad2");
        await PublishTemplateAsync(broadKey);
        var brokenKey = await DraftOnlyTemplateAsync();
        var broadScope = UniqueScope("res-d");
        var narrowScope = $"{broadScope}/b";

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var broad = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Broad good", ScopePathPrefix = broadScope, EmailTemplateKey = broadKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(broad.Id!.Value);

        // Broken rule inserted directly — the service would refuse to save it pointing at an
        // unpublished template.
        var brokenId = Guid.NewGuid();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = brokenId, Key = UniqueKey("narrowbroken"), Name = "Narrow broken",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = narrowScope,
            EmailTemplateKey = brokenKey, Audience = NotificationRuleAudiences.PageWatchers, IsEnabled = true,
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _ruleIds.Add(brokenId);

        var resolved = await sut.ResolveForPagePublishAsync($"{narrowScope}/c");
        Assert.Equal(broadKey, resolved!.TemplateKey);
    }

    [Fact]
    public async Task Resolve_SkipsARuleWhoseTemplateDoesNotExist()
    {
        var scope = UniqueScope("res-e");
        await using var ctx = fixture.CreateContext();
        var ruleId = Guid.NewGuid();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = ruleId, Key = UniqueKey("nofile"), Name = "No template row",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = scope,
            EmailTemplateKey = "does-not-exist-anywhere", Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _ruleIds.Add(ruleId);

        var resolved = await Sut(ctx).ResolveForPagePublishAsync(scope);
        Assert.Null(resolved);
    }

    [Fact]
    public async Task Resolve_SkipsARuleWhoseTemplateIsForAnotherTrigger()
    {
        var key = UniqueKey("othertrigtpl");
        await PublishTemplateAsync(
            key, trigger: EmailTemplateTriggers.ListSignupConfirmation,
            subject: "Confirm {{ListName}}", body: "[Confirm]({{ConfirmUrl}})");
        var scope = UniqueScope("res-f");
        await using var ctx = fixture.CreateContext();
        var ruleId = Guid.NewGuid();
        ctx.NotificationRules.Add(new NotificationRule
        {
            Id = ruleId, Key = UniqueKey("othertrig"), Name = "Other trigger",
            Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = scope,
            EmailTemplateKey = key, Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _ruleIds.Add(ruleId);

        var resolved = await Sut(ctx).ResolveForPagePublishAsync(scope);
        Assert.Null(resolved);
    }

    [Fact]
    public async Task Resolve_WithEveryPagePublishedRuleDisabled_ReturnsNull()
    {
        await DisableAllEnabledRulesAsync();
        await using var ctx = fixture.CreateContext();

        var resolved = await Sut(ctx).ResolveForPagePublishAsync($"anything-{Guid.NewGuid():N}");
        Assert.Null(resolved);
    }

    [Fact]
    public async Task Resolve_ReturnsThePublishedVersionIdAndNumber()
    {
        var templateKey = UniqueKey("t");
        var templateId = await PublishTemplateAsync(templateKey, subject: "V1 {{PageTitle}}");
        var scope = UniqueScope("res-g");

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Versioned", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(templateId, "admin");
        await templates.SaveDraftAsync(templateId, "V2 {{PageTitle}}", "V2 body [link]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(templateId, "admin");

        var resolved = await sut.ResolveForPagePublishAsync(scope);
        Assert.Equal(2, resolved!.TemplateVersion);
    }

    [Fact]
    public async Task Resolve_IgnoresAnUnpublishedNewerDraft()
    {
        var templateKey = UniqueKey("t");
        var templateId = await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("res-h");

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Draft ignored", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(templateId, "admin");
        await templates.SaveDraftAsync(templateId, "Draft {{PageTitle}}", "Draft body [link]({{UnsubscribeUrl}})", "admin");

        var resolved = await sut.ResolveForPagePublishAsync(scope);
        Assert.Equal(1, resolved!.TemplateVersion);
    }

    [Fact]
    public async Task ARuleWhoseTemplateHasOnlyAScheduledVersion_ShowsNotSending_WithTheStartDate()
    {
        // A rule can only be created against a template that already has something live, so the
        // template is published first and the rule created against it, exactly as it would be in
        // practice — the version then lapses and a second one is scheduled to replace it.
        var templateKey = UniqueKey("t");
        var templateId = await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("res-sched");
        var from = DateTime.UtcNow.AddDays(3);

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Scheduled only", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var templates = new EmailTemplateService(ctx);
        var v1 = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == templateId);
        await TemplateWindowTestHelper.EndWindowAsync(templates, templateId, v1.VersionId, v1.PublishFromUtc);

        await templates.GetOrCreateDraftAsync(templateId, "admin");
        await templates.SaveDraftAsync(templateId, "S2 {{PageTitle}}", "B2 [link]({{UnsubscribeUrl}})", "admin");
        var scheduleOutcome = await templates.ScheduleVersionAsync(templateId, 2, from, null, "admin");

        var view = await sut.GetAsync(rule.Id!.Value);

        Assert.Equal(TemplateScheduleStatus.Scheduled, scheduleOutcome.Status);
        Assert.Equal(NotificationRuleProblem.TemplateNotPublished, view!.Problem);
        Assert.Equal(2, view.TemplateNextScheduledVersion);
        Assert.NotNull(view.TemplateNextScheduledFromUtc);
        Assert.True((from - view.TemplateNextScheduledFromUtc!.Value).Duration() < TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task ARuleWhoseTemplateWindowEnded_ShowsNotSending()
    {
        var templateKey = UniqueKey("t");
        var templateId = await PublishTemplateAsync(templateKey);
        var scope = UniqueScope("res-ended");

        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var rule = await sut.CreateAsync(
            new NotificationRuleInput { Name = "Will end", ScopePathPrefix = scope, EmailTemplateKey = templateKey, IsEnabled = true },
            "admin");
        _ruleIds.Add(rule.Id!.Value);

        var templates = new EmailTemplateService(ctx);
        var version = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == templateId);
        await TemplateWindowTestHelper.EndWindowAsync(templates, templateId, version.VersionId, version.PublishFromUtc);

        var view = await sut.GetAsync(rule.Id!.Value);

        Assert.Equal(NotificationRuleProblem.TemplateNotPublished, view!.Problem);
        Assert.Null(view.TemplateNextScheduledVersion);
    }

    // ── List joined rules ──────────────────────────────────────────────────

    private async Task<string> AddListAsync(bool deleted = false)
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        var key = $"rl-{Guid.NewGuid():N}"[..16];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = key, Name = $"List {key}", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            DeletedAtUtc = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return key;
    }

    private async Task<string> PublishListTemplateAsync()
    {
        var id = await PublishTemplateAsync(
            trigger: EmailTemplateTriggers.ListJoined, subject: "Joined {{ListName}}",
            body: "Welcome to {{ListName}}. [Leave]({{UnsubscribeUrl}})");
        await using var ctx = fixture.CreateContext();
        return await ctx.EmailTemplates.Where(t => t.Id == id).Select(t => t.Key).SingleAsync();
    }

    private async Task<Guid> CreateListRuleAsync(
        NotificationRuleService sut, string templateKey, string listKey, bool enabled, string? name = null)
    {
        var result = await sut.CreateAsync(new NotificationRuleInput
        {
            Name = name ?? $"List rule {Guid.NewGuid():N}"[..20],
            Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = listKey,
            EmailTemplateKey = templateKey,
            IsEnabled = enabled
        }, "admin");
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Value)));
        _ruleIds.Add(result.Id!.Value);
        return result.Id.Value;
    }

    [Fact]
    public async Task ResolveForListJoin_PrefersTheListRuleOverTheEveryListRule()
    {
        var listKey = await AddListAsync();
        var every = await PublishListTemplateAsync();
        var specific = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await CreateListRuleAsync(sut, every, "", enabled: true);
        var listRuleId = await CreateListRuleAsync(sut, specific, listKey, enabled: true);

        var resolved = await sut.ResolveForListJoinAsync(listKey);

        Assert.NotNull(resolved);
        Assert.Equal(listRuleId, resolved!.RuleId);
        Assert.Equal(specific, resolved.TemplateKey);
    }

    [Fact]
    public async Task ResolveForListJoin_FallsBackToTheEveryListRuleForAnotherList()
    {
        var listKey = await AddListAsync();
        var otherKey = await AddListAsync();
        var every = await PublishListTemplateAsync();
        var specific = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var everyId = await CreateListRuleAsync(sut, every, "", enabled: true);
        await CreateListRuleAsync(sut, specific, listKey, enabled: true);

        var resolved = await sut.ResolveForListJoinAsync(otherKey);

        Assert.Equal(everyId, resolved!.RuleId);
    }

    [Fact]
    public async Task ResolveForListJoin_SkipsADisabledRule()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await CreateListRuleAsync(sut, template, listKey, enabled: false);

        Assert.Null(await sut.ResolveForListJoinAsync(listKey));
    }

    [Fact]
    public async Task ResolveForListJoin_SkipsARuleWhoseTemplateIsUnpublished()
    {
        var listKey = await AddListAsync();
        var published = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var ruleId = await CreateListRuleAsync(sut, published, listKey, enabled: true);

        // Point the rule at a template with no published version.
        var draftId = Guid.NewGuid();
        _templateIds.Add(draftId);
        var draftKey = UniqueKey("ldraft");
        await using (var other = fixture.CreateContext())
        {
            other.EmailTemplates.Add(new EmailTemplate
            {
                Id = draftId, Key = draftKey, Name = "Draft", Trigger = EmailTemplateTriggers.ListJoined,
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await other.SaveChangesAsync();
            await other.NotificationRules.Where(r => r.Id == ruleId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.EmailTemplateKey, draftKey));
        }

        await using var fresh = fixture.CreateContext();
        Assert.Null(await Sut(fresh).ResolveForListJoinAsync(listKey));
    }

    [Fact]
    public async Task ResolveForPagePublish_IgnoresListJoinedRules()
    {
        await DisableAllEnabledRulesAsync();
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await CreateListRuleAsync(sut, template, listKey, enabled: true);

        Assert.Null(await sut.ResolveForPagePublishAsync("guidance/anything"));
    }

    [Fact]
    public async Task Create_ListJoined_WithAnUnknownList_IsRefused()
    {
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = "Unknown list", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = "no-such-list", EmailTemplateKey = template, IsEnabled = true
        }, "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.ScopeListKey));
    }

    [Fact]
    public async Task Create_ListJoined_WithADeletedList_IsRefused()
    {
        var gone = await AddListAsync(deleted: true);
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = "Deleted list", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = gone, EmailTemplateKey = template, IsEnabled = true
        }, "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.ScopeListKey));
    }

    [Fact]
    public async Task Create_ListJoined_WithAPagePublishedTemplate_IsRefused()
    {
        var pageTemplateId = await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var key = await ctx.EmailTemplates.Where(t => t.Id == pageTemplateId).Select(t => t.Key).SingleAsync();

        var result = await Sut(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = "Wrong template", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = "", EmailTemplateKey = key, IsEnabled = false
        }, "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.EmailTemplateKey));
    }

    [Fact]
    public async Task Create_ListJoined_TwoEnabledRulesForTheSameList_SecondIsRefused()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await CreateListRuleAsync(sut, template, listKey, enabled: true);

        var second = await sut.CreateAsync(new NotificationRuleInput
        {
            Name = "Second", Trigger = EmailTemplateTriggers.ListJoined,
            ScopeListKey = listKey, EmailTemplateKey = template, IsEnabled = true
        }, "admin");

        Assert.False(second.Succeeded);
        Assert.Contains(second.Errors, e => e.Key == nameof(NotificationRuleInput.ScopeListKey));
    }

    [Fact]
    public async Task Create_ListJoined_SetsTheTriggeringSubscriberAudience()
    {
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var id = await CreateListRuleAsync(Sut(ctx), template, "", enabled: false);

        var rule = await ctx.NotificationRules.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.Equal(EmailTemplateTriggers.ListJoined, rule.Trigger);
        Assert.Equal(NotificationRuleAudiences.TriggeringSubscriber, rule.Audience);
        Assert.Equal(string.Empty, rule.ScopePathPrefix);
    }

    [Fact]
    public async Task Update_CannotChangeTheTrigger()
    {
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var id = await CreateListRuleAsync(sut, template, "", enabled: false);

        var result = await sut.UpdateAsync(id, new NotificationRuleInput
        {
            Name = "Renamed", Trigger = EmailTemplateTriggers.PagePublished,
            ScopePathPrefix = UniqueScope("t"), EmailTemplateKey = template, IsEnabled = false
        }, "admin");

        // The trigger in the input is ignored; the rule is still a List joined rule, so a
        // page-published template check is not applied and the save succeeds unchanged.
        Assert.True(result.Succeeded);
        var rule = await fixtureReadAsync(id);
        Assert.Equal(EmailTemplateTriggers.ListJoined, rule.Trigger);
        Assert.Equal(string.Empty, rule.ScopePathPrefix);
        Assert.Equal("Renamed", rule.Name);
    }

    private async Task<NotificationRule> fixtureReadAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationRules.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    [Fact]
    public async Task EveryCreateUpdateEnableDisableDelete_OfAListJoinedRule_WritesAnAuditEntry()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var id = await CreateListRuleAsync(sut, template, listKey, enabled: false);
        Assert.True((await sut.UpdateAsync(id, new NotificationRuleInput
        {
            Name = "Edited", ScopeListKey = listKey, EmailTemplateKey = template, IsEnabled = false
        }, "admin")).Succeeded);
        Assert.True((await sut.SetEnabledAsync(id, true, "admin")).Succeeded);
        Assert.True((await sut.SetEnabledAsync(id, false, "admin")).Succeeded);
        Assert.True(await sut.DeleteAsync(id));

        var audit = await AuditForAsync(id);
        Assert.Equal(5, audit.Count);
    }

    [Fact]
    public async Task GetAllAndGet_ListJoinedRule_ShowTheListAndAnEnglishSentence()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var id = await CreateListRuleAsync(sut, template, listKey, enabled: false);

        // The list screen reads GetAllAsync and the edit screen reads GetAsync. Both show the list.
        var fromAll = (await sut.GetAllAsync()).Single(r => r.Id == id);
        var fromOne = await sut.GetAsync(id);

        foreach (var view in new[] { fromAll, fromOne! })
        {
            Assert.Equal(listKey, view.ScopeListKey);
            Assert.Equal($"List {listKey}", view.ScopeListName);
            Assert.StartsWith($"When someone joins the List {listKey} mailing list", view.Sentence);
            Assert.Equal(NotificationRuleProblem.None, view.Problem);
        }
    }
}
