using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Archiving a whole email template: only when nothing uses it, soft-archived so the key stays
/// reserved and past sends keep the template's name.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateArchivingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string UnsubscribeSuffix = " {{UnsubscribeUrl}}";

    private readonly Guid _templateId = Guid.NewGuid();
    private readonly List<Guid> _ruleIds = [];
    private readonly List<Guid> _extraTemplateIds = [];
    private string _key = string.Empty;

    public async Task InitializeAsync()
    {
        _key = $"arc-tmpl-{_templateId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(NewTemplate(_templateId, _key, "Archive me"));
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationRules.Where(r => _ruleIds.Contains(r.Id)).ExecuteDeleteAsync();
        var ids = _extraTemplateIds.Append(_templateId).ToList();
        var versionIds = await ctx.EmailTemplateVersions
            .Where(v => ids.Contains(v.EmailTemplateId)).Select(v => v.Id).ToListAsync();
        await ctx.NotificationSends
            .Where(s => s.EmailTemplateVersionId != null && versionIds.Contains(s.EmailTemplateVersionId!.Value))
            .ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => ids.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private static EmailTemplate NewTemplate(Guid id, string key, string name) => new()
    {
        Id = id, Key = key, Name = name,
        CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
    };

    private EmailTemplateService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task AddRuleAsync(string templateKey, string name, bool enabled = true)
    {
        await using var ctx = fixture.CreateContext();
        var rule = new NotificationRule
        {
            Id = Guid.NewGuid(),
            Key = $"dr-{Guid.NewGuid():N}"[..20],
            Name = name,
            Trigger = EmailTemplateTriggers.PagePublished,
            ScopePathPrefix = $"del-{Guid.NewGuid():N}"[..16],
            EmailTemplateKey = templateKey,
            Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = enabled,
            CreatedAtUtc = DateTime.UtcNow, CreatedBy = "test",
            UpdatedAtUtc = DateTime.UtcNow, UpdatedBy = "test"
        };
        _ruleIds.Add(rule.Id);
        ctx.NotificationRules.Add(rule);
        await ctx.SaveChangesAsync();
    }

    // EnableRetryOnFailure runs the delegate again on the same context. The retry must redo the
    // change the database rolled back, and write one history row, not two or none.
    [Fact]
    public async Task Archive_WhenTheFirstCommitIsRetried_ArchivesOnce_WithOneEvent()
    {
        var interceptor = new FailFirstCommitInterceptor();
        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            var outcome = await Sut(ctx).ArchiveTemplateAsync(_templateId, "admin-sub");
            Assert.Equal(TemplateArchiveStatus.Archived, outcome.Status);
        }

        Assert.Equal(2, interceptor.Commits);
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.EmailTemplates.SingleAsync(t => t.Id == _templateId)).ArchivedAtUtc);
        Assert.Equal(1, await verify.EmailTemplateEvents.CountAsync(e =>
            e.EmailTemplateId == _templateId && e.Action == EmailTemplateEventActions.Archived));
    }

    [Fact]
    public async Task Restore_WhenTheFirstCommitIsRetried_RestoresOnce_WithOneEvent()
    {
        await using (var archive = fixture.CreateContext())
        {
            await Sut(archive).ArchiveTemplateAsync(_templateId, "admin-sub");
        }

        var interceptor = new FailFirstCommitInterceptor();
        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            var outcome = await Sut(ctx).RestoreTemplateAsync(_templateId, "admin-sub");
            Assert.Equal(TemplateRestoreStatus.Restored, outcome.Status);
        }

        Assert.Equal(2, interceptor.Commits);
        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.EmailTemplates.SingleAsync(t => t.Id == _templateId)).ArchivedAtUtc);
        Assert.Equal(1, await verify.EmailTemplateEvents.CountAsync(e =>
            e.EmailTemplateId == _templateId && e.Action == EmailTemplateEventActions.Restored));
    }

    [Fact]
    public async Task CheckArchive_ForACustomTemplateNothingUses_IsAllowed()
    {
        await using var ctx = fixture.CreateContext();

        var check = await Sut(ctx).CheckTemplateArchiveAsync(_templateId);

        Assert.Equal(TemplateArchiveStatus.Allowed, check.Status);
        Assert.Empty(check.Reasons);
    }

    [Fact]
    public async Task CheckArchive_ForAnUnknownTemplate_IsNotFound()
    {
        await using var ctx = fixture.CreateContext();

        var check = await Sut(ctx).CheckTemplateArchiveAsync(Guid.NewGuid());

        Assert.Equal(TemplateArchiveStatus.NotFound, check.Status);
    }

    [Fact]
    public async Task CheckArchive_WhenARuleUsesTheTemplate_NamesTheRule_EvenIfTheRuleIsSwitchedOff()
    {
        await AddRuleAsync(_key, "Guidance changes", enabled: false);
        await using var ctx = fixture.CreateContext();

        var check = await Sut(ctx).CheckTemplateArchiveAsync(_templateId);

        Assert.Equal(TemplateArchiveStatus.Refused, check.Status);
        Assert.Equal(["The email rule 'Guidance changes' uses it"], check.Reasons);
    }

    [Fact]
    public async Task CheckArchive_ForABuiltInTemplate_IsRefused()
    {
        await using var seed = fixture.CreateContext();
        var builtInKey = EmailTemplateCatalogue.PageFollowWelcomeKey;
        var builtIn = await seed.EmailTemplates.SingleOrDefaultAsync(t => t.Key == builtInKey);
        if (builtIn is null)
        {
            builtIn = NewTemplate(Guid.NewGuid(), builtInKey, "Page follow welcome");
            seed.EmailTemplates.Add(builtIn);
            await seed.SaveChangesAsync();
            _extraTemplateIds.Add(builtIn.Id);
        }

        await using var ctx = fixture.CreateContext();
        var check = await Sut(ctx).CheckTemplateArchiveAsync(builtIn.Id);

        Assert.Equal(TemplateArchiveStatus.Refused, check.Status);
        Assert.Contains("It is built in", check.Reasons);
    }

    [Fact]
    public async Task Archive_WhenARuleUsesTheTemplate_IsRefusedAndNothingChanges()
    {
        await AddRuleAsync(_key, "Guidance changes");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var outcome = await sut.ArchiveTemplateAsync(_templateId, "admin");

        Assert.Equal(TemplateArchiveStatus.Refused, outcome.Status);
        Assert.Single(outcome.Reasons);
        await using var verify = fixture.CreateContext();
        Assert.Null((await verify.EmailTemplates.SingleAsync(t => t.Id == _templateId)).ArchivedAtUtc);
        Assert.NotNull(await sut.GetDetailAsync(_templateId));
    }

    [Fact]
    public async Task Archive_Archives_RecordingWhenAndByWhom_AndKeepsTheRowsAndVersions()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var outcome = await sut.ArchiveTemplateAsync(_templateId, "admin-7");

        Assert.Equal(TemplateArchiveStatus.Archived, outcome.Status);
        await using var verify = fixture.CreateContext();
        var row = await verify.EmailTemplates.SingleAsync(t => t.Id == _templateId);
        Assert.NotNull(row.ArchivedAtUtc);
        Assert.Equal("admin-7", row.ArchivedBy);
        Assert.Equal(1, await verify.EmailTemplateVersions.CountAsync(v => v.EmailTemplateId == _templateId));
    }

    [Fact]
    public async Task AnArchivedTemplate_VanishesFromEveryLookupThatPicksOrSends()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.ArchiveTemplateAsync(_templateId, "admin");

        await using var fresh = fixture.CreateContext();
        var after = Sut(fresh);
        Assert.DoesNotContain(await after.GetAllAsync(), t => t.Id == _templateId);
        Assert.Null(await after.GetByKeyAsync(_key));
        Assert.Null(await after.RenderPublishedAsync(_key, new Dictionary<string, string?>()));
        Assert.Null(await after.GetOrCreateDraftAsync(_templateId, "admin"));
        Assert.False(await after.UpdateDetailsAsync(_templateId, "New name", null, "admin"));
        Assert.True((await after.GetDetailAsync(_templateId))!.Summary.IsArchived);
    }

    [Fact]
    public async Task AnArchivedTemplate_CannotBeArchivedAgain()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.ArchiveTemplateAsync(_templateId, "admin");

        var again = await sut.ArchiveTemplateAsync(_templateId, "admin");

        Assert.Equal(TemplateArchiveStatus.NotFound, again.Status);
        Assert.Equal(TemplateArchiveStatus.NotFound, (await sut.CheckTemplateArchiveAsync(_templateId)).Status);
    }

    [Fact]
    public async Task AnArchivedTemplatesKey_StaysReserved_SoANewTemplateNamedTheSameGetsADifferentKey()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var firstId = await sut.CreateAsync("Reserved key probe", null, EmailTemplateTriggers.PagePublished, "admin");
        _extraTemplateIds.Add(firstId);
        var firstKey = (await ctx.EmailTemplates.SingleAsync(t => t.Id == firstId)).Key;
        await sut.ArchiveTemplateAsync(firstId, "admin");

        var secondId = await sut.CreateAsync("Reserved key probe", null, EmailTemplateTriggers.PagePublished, "admin");
        _extraTemplateIds.Add(secondId);

        var secondKey = (await ctx.EmailTemplates.SingleAsync(t => t.Id == secondId)).Key;
        Assert.NotEqual(firstKey, secondKey);
    }

    [Fact]
    public async Task APastSend_StillResolvesTheArchivedTemplatesName()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        var version = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);

        // A send recorded against the version is what the send history reads the name through.
        // Archiving the template must not lose that join (so no global filter on templates).
        var name = await ctx.EmailTemplateVersions
            .Where(v => v.Id == version.Id).Select(v => v.EmailTemplate.Name).SingleAsync();
        await sut.ArchiveTemplateAsync(_templateId, "admin");

        await using var fresh = fixture.CreateContext();
        var nameAfter = await fresh.EmailTemplateVersions
            .Where(v => v.Id == version.Id).Select(v => v.EmailTemplate.Name).SingleAsync();
        Assert.Equal(name, nameAfter);
        var rendered = await Sut(fresh).RenderVersionByIdAsync(version.Id, new Dictionary<string, string?>());
        Assert.NotNull(rendered);
    }
}
