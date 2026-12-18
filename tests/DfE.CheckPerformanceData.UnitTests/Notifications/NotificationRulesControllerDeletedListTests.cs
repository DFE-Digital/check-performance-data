using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// A List joined rule can outlive its list. Its edit form must keep the rule's own key selected.
// Without it, the browser posts the first option, "Any mailing list", and a save widens the rule.
public sealed partial class NotificationRulesControllerTests
{
    private const string DeletedListKey = "ks4-pilot";

    private NotificationRuleView RuleForADeletedList() => View() with
    {
        Trigger = EmailTemplateTriggers.ListJoined, ScopeListKey = DeletedListKey, EmailTemplateKey = "list-welcome"
    };

    [Fact]
    public async Task Edit_RuleWhoseListWasDeleted_OffersTheKeyAsASelectedDeletedListOption()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(RuleForADeletedList());
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([List("news", "News")]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Edit(RuleId, CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(["", "news", DeletedListKey], model.ListOptions.Select(o => o.Value));
        Assert.Equal($"{DeletedListKey} (deleted list)", model.ListOptions[2].Text);
        Assert.Equal(DeletedListKey, model.ScopeListKey);
    }

    [Fact]
    public async Task Edit_Post_RefusedForADeletedList_KeepsTheDeletedListOption()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(RuleForADeletedList());
        _rules.UpdateAsync(RuleId, Arg.Any<NotificationRuleInput>(), Arg.Any<string?>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult
            {
                Id = RuleId,
                Errors = [new(nameof(NotificationRuleInput.ScopeListKey), "Select a mailing list that exists")]
            });
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([List("news", "News")]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Edit(RuleId, new NotificationRuleFormModel
        {
            Name = "Renamed", ScopeListKey = DeletedListKey, EmailTemplateKey = "list-welcome", IsEnabled = true
        }, CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.ListOptions, o => o.Value == DeletedListKey && o.Text.EndsWith("(deleted list)"));
    }

    [Fact]
    public async Task Edit_RuleForAnyList_AddsNoDeletedListOption()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(RuleForADeletedList() with { ScopeListKey = "" });
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([List("news", "News")]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Edit(RuleId, CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(["", "news"], model.ListOptions.Select(o => o.Value));
    }
}
