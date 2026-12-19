using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// An admin saves a rule from a form that loaded an older row. The save is refused, in the same
// statement that would have written it, and the other admin's change stays.
public sealed partial class NotificationRuleServiceTests
{
    private async Task<(Guid RuleId, string TemplateKey, uint Version)> NewRuleWithVersionAsync()
    {
        var listKey = await AddListAsync();
        var template = await PublishListTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var id = await CreateListRuleAsync(Sut(ctx), template, listKey, enabled: false, name: "Version rule");
        await using var read = fixture.CreateContext();
        return (id, template, (await Sut(read).GetAsync(id))!.Version);
    }

    private static NotificationRuleInput Rename(string name, string listKey, string templateKey) => new()
    {
        Name = name, Trigger = EmailTemplateTriggers.ListJoined, ScopeListKey = listKey,
        EmailTemplateKey = templateKey, IsEnabled = false
    };

    [Fact]
    public async Task GetAsync_GivesTheRowVersion_ThatChangesWhenTheRuleIsSaved()
    {
        var (id, _, version) = await NewRuleWithVersionAsync();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).SetEnabledAsync(id, true, "admin");

        await using var read = fixture.CreateContext();
        Assert.NotEqual(version, (await Sut(read).GetAsync(id))!.Version);
    }

    [Fact]
    public async Task Update_WithTheLoadedVersion_Saves()
    {
        var (id, template, version) = await NewRuleWithVersionAsync();
        await using var ctx = fixture.CreateContext();
        var listKey = (await Sut(ctx).GetAsync(id))!.ScopeListKey;

        var result = await Sut(ctx).UpdateAsync(id, Rename("Renamed", listKey, template), "admin", version);

        Assert.True(result.Succeeded);
        await using var check = fixture.CreateContext();
        Assert.Equal("Renamed", (await check.NotificationRules.SingleAsync(r => r.Id == id)).Name);
    }

    [Fact]
    public async Task Update_WithAStaleVersion_IsRefused_AndKeepsTheOtherAdminsChange()
    {
        var (id, template, version) = await NewRuleWithVersionAsync();
        await using var other = fixture.CreateContext();
        var listKey = (await Sut(other).GetAsync(id))!.ScopeListKey;
        Assert.True((await Sut(other).UpdateAsync(id, Rename("Theirs", listKey, template), "other", version)).Succeeded);

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            Sut(ctx).UpdateAsync(id, Rename("Mine", listKey, template), "admin", version));

        await using var check = fixture.CreateContext();
        Assert.Equal("Theirs", (await check.NotificationRules.SingleAsync(r => r.Id == id)).Name);
    }

    [Fact]
    public async Task SetEnabled_WithAStaleVersion_IsRefused_AndWithTheFreshOneSaves()
    {
        var (id, _, version) = await NewRuleWithVersionAsync();
        await using var other = fixture.CreateContext();
        await Sut(other).SetEnabledAsync(id, true, "other");

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            Sut(ctx).SetEnabledAsync(id, false, "admin", version));

        await using var read = fixture.CreateContext();
        var fresh = (await Sut(read).GetAsync(id))!.Version;
        await using var again = fixture.CreateContext();
        Assert.True((await Sut(again).SetEnabledAsync(id, false, "admin", fresh)).Succeeded);
    }

    [Fact]
    public async Task Delete_WithAStaleVersion_IsRefused_AndKeepsTheRule()
    {
        var (id, _, version) = await NewRuleWithVersionAsync();
        await using var other = fixture.CreateContext();
        await Sut(other).SetEnabledAsync(id, true, "other");

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => Sut(ctx).DeleteAsync(id, version));

        await using var check = fixture.CreateContext();
        Assert.True(await check.NotificationRules.AnyAsync(r => r.Id == id));
    }

    [Fact]
    public async Task Delete_WithTheFreshVersion_RemovesTheRule()
    {
        var (id, _, version) = await NewRuleWithVersionAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).DeleteAsync(id, version));

        await using var check = fixture.CreateContext();
        Assert.False(await check.NotificationRules.AnyAsync(r => r.Id == id));
    }
}
