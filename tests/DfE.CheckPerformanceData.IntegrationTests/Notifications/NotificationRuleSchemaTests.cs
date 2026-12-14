using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Pins what the migration itself is responsible for: the seeded site-wide rule that preserves
/// existing behaviour, and the database-level guarantee that two enabled rules can never share a
/// scope (belt-and-braces alongside the service's own check).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationRuleSchemaTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _ruleIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationRules.Where(r => _ruleIds.Contains(r.Id)).ExecuteDeleteAsync();
    }

    private NotificationRule NewRule(string prefix, bool enabled = true) =>
        Track(new NotificationRule
        {
            Id = Guid.NewGuid(),
            Key = $"rt-{Guid.NewGuid():N}"[..20],
            Name = "Test rule",
            Trigger = EmailTemplateTriggers.PagePublished,
            ScopePathPrefix = prefix,
            EmailTemplateKey = "page-changed",
            Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = enabled,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = "test",
            UpdatedAtUtc = DateTime.UtcNow,
            UpdatedBy = "test"
        });

    private NotificationRule Track(NotificationRule rule)
    {
        _ruleIds.Add(rule.Id);
        return rule;
    }

    [Fact]
    public async Task Migration_SeedsTheSiteWidePageChangeRule()
    {
        await using var ctx = fixture.CreateContext();
        var seeded = await ctx.NotificationRules.SingleAsync(r => r.Key == "page-change");

        Assert.Equal(EmailTemplateTriggers.PagePublished, seeded.Trigger);
        Assert.Equal(string.Empty, seeded.ScopePathPrefix);
        Assert.Equal(IPagePublishNotifier.PageChangedTemplateKey, seeded.EmailTemplateKey);
        Assert.Equal(NotificationRuleAudiences.PageWatchers, seeded.Audience);
        Assert.True(seeded.IsEnabled);
    }

    [Fact]
    public async Task TwoEnabledRulesWithTheSameTriggerAndScope_AreRejectedByTheDatabase()
    {
        var prefix = $"rt-scope-{Guid.NewGuid():N}"[..24];

        await using var ctx1 = fixture.CreateContext();
        ctx1.NotificationRules.Add(NewRule(prefix));
        await ctx1.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        ctx2.NotificationRules.Add(NewRule(prefix));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx2.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal("ux_notification_rules_enabled_scope", pg.ConstraintName);
    }

    [Fact]
    public async Task ADisabledRuleMayShareAScopeWithAnEnabledOne()
    {
        var prefix = $"rt-scope-{Guid.NewGuid():N}"[..24];

        await using var ctx1 = fixture.CreateContext();
        ctx1.NotificationRules.Add(NewRule(prefix, enabled: true));
        await ctx1.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        ctx2.NotificationRules.Add(NewRule(prefix, enabled: false));
        await ctx2.SaveChangesAsync(); // does not throw
    }

    [Fact]
    public async Task RuleKeysAreUnique()
    {
        var key = $"rt-key-{Guid.NewGuid():N}"[..20];

        await using var ctx1 = fixture.CreateContext();
        var first = NewRule($"rt-a-{Guid.NewGuid():N}");
        first.Key = key;
        ctx1.NotificationRules.Add(first);
        await ctx1.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        var second = NewRule($"rt-b-{Guid.NewGuid():N}");
        second.Key = key;
        ctx2.NotificationRules.Add(second);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx2.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal("ux_notification_rules_key", pg.ConstraintName);
    }

    [Fact]
    public async Task NotificationSend_CarriesARuleKey()
    {
        var pageId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var send = new NotificationSend
        {
            Id = Guid.NewGuid(),
            Kind = "PageChanged",
            PageNodeId = pageId,
            RuleKey = "page-change",
            Subject = "Test",
            CreatedAtUtc = DateTime.UtcNow,
            RecipientCount = 0
        };
        ctx.NotificationSends.Add(send);
        await ctx.SaveChangesAsync();

        await using var verify = fixture.CreateContext();
        var reloaded = await verify.NotificationSends.SingleAsync(s => s.Id == send.Id);
        Assert.Equal("page-change", reloaded.RuleKey);

        await verify.NotificationSends.Where(s => s.Id == send.Id).ExecuteDeleteAsync();
    }

    private NotificationRule NewListRule(string listKey, bool enabled = true)
    {
        var rule = NewRule(string.Empty, enabled);
        rule.Trigger = EmailTemplateTriggers.ListJoined;
        rule.ScopeListKey = listKey;
        rule.EmailTemplateKey = "list-welcome";
        rule.Audience = NotificationRuleAudiences.TriggeringSubscriber;
        return rule;
    }

    [Fact]
    public async Task TwoEnabledListJoinedRules_ForTheSameList_AreRefused()
    {
        var listKey = $"rt-list-{Guid.NewGuid():N}"[..20];

        await using var ctx1 = fixture.CreateContext();
        ctx1.NotificationRules.Add(NewListRule(listKey));
        await ctx1.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        ctx2.NotificationRules.Add(NewListRule(listKey));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx2.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal("ux_notification_rules_enabled_scope", pg.ConstraintName);
    }

    [Fact]
    public async Task ListJoinedRules_ForDifferentLists_CanBothBeEnabled()
    {
        await using var ctx = fixture.CreateContext();
        ctx.NotificationRules.Add(NewListRule($"rt-list-a-{Guid.NewGuid():N}"[..20]));
        ctx.NotificationRules.Add(NewListRule($"rt-list-b-{Guid.NewGuid():N}"[..20]));

        await ctx.SaveChangesAsync(); // does not throw
    }

    [Fact]
    public async Task SeededListWelcomeRule_IsDisabled()
    {
        await using var ctx = fixture.CreateContext();
        var seeded = await ctx.NotificationRules.SingleAsync(r => r.Key == "list-welcome");

        Assert.Equal(EmailTemplateTriggers.ListJoined, seeded.Trigger);
        Assert.Equal(string.Empty, seeded.ScopeListKey);
        Assert.Equal("list-welcome", seeded.EmailTemplateKey);
        Assert.Equal(NotificationRuleAudiences.TriggeringSubscriber, seeded.Audience);
        Assert.False(seeded.IsEnabled);
    }
}
