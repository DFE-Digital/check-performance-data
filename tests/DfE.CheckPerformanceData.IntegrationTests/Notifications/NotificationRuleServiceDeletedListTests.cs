using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// A List joined rule outlives its list. A later save must not keep the deleted key, and must not
// quietly become a rule for every list.
public sealed partial class NotificationRuleServiceTests
{
    [Fact]
    public async Task Update_ListJoinedRule_AfterItsListIsDeleted_RefusesTheDeletedKey()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var ruleId = await CreateListRuleAsync(sut, template, listKey, enabled: true, name: "Pilot welcome");
        var listId = await ctx.MailingLists.Where(l => l.Key == listKey).Select(l => l.Id).SingleAsync();
        await new MailingListAdminService(ctx).DeleteAsync(listId, "admin");

        var result = await sut.UpdateAsync(ruleId, new NotificationRuleInput
        {
            Name = "Pilot welcome renamed", ScopeListKey = listKey, EmailTemplateKey = template, IsEnabled = true
        }, "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.ScopeListKey));
        await using var check = fixture.CreateContext();
        var stored = await check.NotificationRules.SingleAsync(r => r.Id == ruleId);
        Assert.Equal("Pilot welcome", stored.Name);
        Assert.Equal(listKey, stored.ScopeListKey);
    }

    [Fact]
    public async Task ListChoices_AreNamesOnly_AndKeepAStoredKeyWhoseListIsGone()
    {
        var listKey = await AddListAsync();
        await using var ctx = fixture.CreateContext();

        var choices = await Sut(ctx).GetListChoicesAsync("gone-list-key");

        Assert.Contains(choices, c => c.Key == listKey && !c.Deleted);
        var gone = Assert.Single(choices, c => c.Deleted);
        Assert.Equal("gone-list-key", gone.Key);
    }

    [Fact]
    public async Task Create_WithThePageDigestTrigger_IsRefused()
    {
        // Summary emails have no rules. The digest gather picks its template by trigger.
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).CreateAsync(new NotificationRuleInput
        {
            Name = "Digest rule", Trigger = EmailTemplateTriggers.PageDigest,
            EmailTemplateKey = template, IsEnabled = true
        }, "admin");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Key == nameof(NotificationRuleInput.Trigger));
        Assert.False(await ctx.NotificationRules.AnyAsync(r => r.Name == "Digest rule"));
    }
}
