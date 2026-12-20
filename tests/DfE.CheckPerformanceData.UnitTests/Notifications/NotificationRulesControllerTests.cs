using System.Reflection;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed partial class NotificationRulesControllerTests
{
    private static readonly Guid RuleId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly INotificationRuleService _rules = Substitute.For<INotificationRuleService>();
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();
    private readonly IMailingListAdminService _lists = Substitute.For<IMailingListAdminService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();

    public NotificationRulesControllerTests()
    {
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        // What a form offers is decided in the rule service (NotificationRuleChoicesTests). Here the
        // substitute applies the same rule to whatever templates and lists a test sets up.
        _rules.GetTemplateChoicesAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async call => NotificationRuleChoices.Templates(
                await _templates.GetAllAsync(), call.ArgAt<string?>(0), call.ArgAt<string?>(1)));
        _rules.GetListChoicesAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async call => NotificationRuleChoices.Lists(
                (await _lists.GetAllAsync()).Select(l => new MailingListName(l.Key, l.Name)), call.ArgAt<string?>(0)));
    }

    private NotificationRulesController Build()
    {
        _currentUser.UserId.Returns("admin-sub");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        var httpContext = new DefaultHttpContext();
        var controller = new NotificationRulesController(_rules, _currentUser, _settings)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static NotificationRuleView View(
        Guid? id = null, string name = "Page change", string scope = "", bool enabled = true,
        NotificationRuleProblem problem = NotificationRuleProblem.None) => new()
        {
            Id = id ?? RuleId, Key = "page-change", Name = name, Trigger = EmailTemplateTriggers.PagePublished,
            ScopePathPrefix = scope, EmailTemplateKey = "page-changed", Audience = NotificationRuleAudiences.PageWatchers,
            IsEnabled = enabled, Problem = problem, ScopeHasPage = true, Sentence = "Sentence", UpdatedAtUtc = DateTime.UtcNow
        };

    private static EmailTemplateSummary Published(string key, string name, int version = 1) => new()
    {
        Id = Guid.NewGuid(), Key = key, Name = name, Trigger = EmailTemplateTriggers.PagePublished,
        PublishedVersion = version, LatestVersion = version
    };

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void Controller_IsGatedByTheNotificationRulesSection()
    {
        var gate = typeof(NotificationRulesController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationRules, gate!.SectionKey);
    }

    [Fact]
    public void EveryPostAction_ValidatesTheAntiforgeryToken()
    {
        var postMethods = typeof(NotificationRulesController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_ReturnsThePageTheServiceGives()
    {
        var page = new AdminListPage<NotificationRuleView>([View(name: "B"), View(Guid.NewGuid(), name: "A")], 2, 1, 20);
        _rules.GetPageAsync(1, 20, Arg.Any<CancellationToken>()).Returns(page);

        var result = await Build().Index(1, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<NotificationRulesIndexViewModel>(view.Model);
        Assert.Same(page, vm.Rules);
    }

    // The service pages and clamps (NotificationRuleServiceTests). The controller passes the page
    // asked for and the CMS:PageLength setting.
    [Fact]
    public async Task Index_PageSize_ComesFromTheCmsPageLengthSetting()
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(5);
        _rules.GetPageAsync(3, 5, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<NotificationRuleView>([View()], 11, 3, 5));

        var vm = Assert.IsType<NotificationRulesIndexViewModel>(
            Assert.IsType<ViewResult>(await controller.Index(3, CancellationToken.None)).Model);

        Assert.Equal(3, vm.Rules.Page);
        Assert.Equal(3, vm.Rules.TotalPages);
        Assert.Equal("/admin/notifications/rules?page=2", NotificationRulesIndexViewModel.PageUrl(2));
    }

    [Fact]
    public async Task Index_SurfacesTheResultAndErrorBanners()
    {
        _rules.GetPageAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<NotificationRuleView>([], 0, 1, 20));
        var controller = Build();
        controller.TempData["NotificationRulesResult"] = "Rule added";
        controller.TempData["NotificationRulesError"] = "Conflict";

        var result = await controller.Index(1, CancellationToken.None);

        var vm = Assert.IsType<NotificationRulesIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Rule added", vm.Result);
        Assert.Equal("Conflict", vm.Error);
    }

    // ── Trigger and list scope ──────────────────────────────────────────────

    private static MailingListSummary List(string key, string name) => new()
    {
        Id = Guid.NewGuid(), Key = key, Name = name, IsActive = true, ActiveMembers = 0, UnconfirmedMembers = 0, TotalMembers = 0,
        JoinedLast7Days = 0, JoinedLast30Days = 0, CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public async Task Create_PostsTheChosenTrigger()
    {
        _rules.CreateAsync(Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = Guid.NewGuid() });

        await Build().Create(new NotificationRuleFormModel
        {
            Name = "Welcome", Trigger = EmailTemplateTriggers.ListJoined, ScopeListKey = "news",
            EmailTemplateKey = "list-welcome", IsEnabled = true
        }, CancellationToken.None);

        await _rules.Received(1).CreateAsync(
            Arg.Is<NotificationRuleInput>(i => i.Trigger == EmailTemplateTriggers.ListJoined && i.ScopeListKey == "news"),
            "admin-sub", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_ListJoined_OffersEveryListPlusAllLists()
    {
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([List("news", "News"), List("alerts", "Alerts")]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Create(CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(["", "alerts", "news"], model.ListOptions.Select(o => o.Value));
        Assert.Equal("Any mailing list", model.ListOptions[0].Text);
        Assert.Equal(EmailTemplateTriggers.PagePublished, model.Trigger);
    }

    [Fact]
    public async Task Create_OffersPublishedTemplatesOfBothTriggers_EachLabelledByTrigger()
    {
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns(
        [
            Published("page-changed", "Page changed"),
            new EmailTemplateSummary
            {
                Id = Guid.NewGuid(), Key = "list-welcome", Name = "List welcome",
                Trigger = EmailTemplateTriggers.ListJoined, PublishedVersion = 1, LatestVersion = 1
            }
        ]);

        var result = await Build().Create(CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.TemplateOptions, o => o.Value == "list-welcome");
        Assert.Contains(model.TemplateOptions, o => o.Value == "page-changed");
    }

    [Fact]
    public async Task Edit_ShowsTheTriggerReadOnly()
    {
        var rule = View() with { Trigger = EmailTemplateTriggers.ListJoined, ScopeListKey = "news", ScopeListName = "News", EmailTemplateKey = "list-welcome" };
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(rule);
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([List("news", "News")]);
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns(
        [
            Published("page-changed", "Page changed"),
            new EmailTemplateSummary
            {
                Id = Guid.NewGuid(), Key = "list-welcome", Name = "List welcome",
                Trigger = EmailTemplateTriggers.ListJoined, PublishedVersion = 1, LatestVersion = 1
            }
        ]);

        var result = await Build().Edit(RuleId, CancellationToken.None);

        var model = Assert.IsType<NotificationRuleFormModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(EmailTemplateTriggers.ListJoined, model.Trigger);
        Assert.Equal("news", model.ScopeListKey);
        Assert.NotNull(model.Id);
        Assert.Equal(["", "list-welcome"], model.TemplateOptions.Select(o => o.Value));
    }

    // ── Create ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_Get_DefaultsToEnabled_AndOffersOnlyPublishedTemplates()
    {
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns(
        [
            Published("a-key", "A", 2),
            new EmailTemplateSummary
            {
                Id = Guid.NewGuid(), Key = "b-key", Name = "B", Trigger = EmailTemplateTriggers.PagePublished,
                PublishedVersion = null, LatestVersion = 1
            }
        ]);

        var result = await Build().Create(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        var model = Assert.IsType<NotificationRuleFormModel>(view.Model);
        Assert.True(model.IsEnabled);
        Assert.Equal(["", "a-key"], model.TemplateOptions.Select(o => o.Value));
        Assert.Contains(model.TemplateOptions, o => o.Value == "a-key" && o.Text == "A (version 2)");
        Assert.True(model.HasPublishedTemplates);
    }

    [Fact]
    public async Task Create_Post_Invalid_ReRendersWithModelStateErrorsInFormOrder()
    {
        _rules.CreateAsync(Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<CancellationToken>()).Returns(
            new NotificationRuleSaveResult
            {
                Errors =
                [
                    new(nameof(NotificationRuleInput.Name), "Enter a name for the rule"),
                    new(nameof(NotificationRuleInput.ScopePathPrefix), "Bad scope")
                ]
            });
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Create(new NotificationRuleFormModel { Name = "" }, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        Assert.True(view.ViewData.ModelState.ContainsKey(nameof(NotificationRuleInput.Name)));
        Assert.True(view.ViewData.ModelState.ContainsKey(nameof(NotificationRuleInput.ScopePathPrefix)));
    }

    [Fact]
    public async Task Create_Post_Valid_RedirectsToIndexWithABanner()
    {
        _rules.CreateAsync(Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        var controller = Build();
        var result = await controller.Create(
            new NotificationRuleFormModel { Name = "Guidance changes" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/rules", redirect.Url);
        Assert.Equal("Rule 'Guidance changes' added", controller.TempData["NotificationRulesResult"]);
        await _rules.Received(1).CreateAsync(
            Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<CancellationToken>());
    }

    // ── Edit ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Edit_Get_KeepsTheCurrentTemplateEvenIfUnpublished()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);

        var result = await Build().Edit(RuleId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationRuleFormModel>(view.Model);
        Assert.Contains(model.TemplateOptions, o => o.Value == "page-changed" && o.Text.Contains("not published"));

        // The carried-over broken option (plus the blank placeholder) makes TemplateOptions.Count
        // 2, which is not "nothing published yet" — the view must not use the raw count to decide
        // which hint to show, or a rule stuck on a broken template gets told the wrong story.
        Assert.False(model.HasPublishedTemplates);
    }

    [Fact]
    public async Task Edit_Get_UnknownRule_Returns404()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns((NotificationRuleView?)null);

        var result = await Build().Edit(RuleId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Edit_Post_Valid_SavesAsTheSignedInAdmin_AndRedirectsToIndexWithABanner()
    {
        _rules.UpdateAsync(RuleId, Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        var controller = Build();
        var result = await controller.Edit(
            RuleId, new NotificationRuleFormModel { Name = "Guidance changes" }, CancellationToken.None);

        Assert.Equal("/admin/notifications/rules", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("Rule 'Guidance changes' updated", controller.TempData["NotificationRulesResult"]);
        await _rules.Received(1).UpdateAsync(
            RuleId, Arg.Is<NotificationRuleInput>(i => i.Name == "Guidance changes"), "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Edit_Post_UnknownRule_Returns404()
    {
        _rules.UpdateAsync(RuleId, Arg.Any<NotificationRuleInput>(), "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult());

        var result = await Build().Edit(RuleId, new NotificationRuleFormModel(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ── Enable / Disable / Delete ──────────────────────────────────────────

    [Fact]
    public async Task Enable_Conflict_RedirectsWithTheErrorBanner()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View(enabled: false));
        _rules.SetEnabledAsync(RuleId, true, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>()).Returns(
            new NotificationRuleSaveResult
            {
                Errors = [new(nameof(NotificationRuleInput.ScopePathPrefix), "The rule 'Other' already covers every page")]
            });

        var controller = Build();
        var result = await controller.Enable(RuleId, null, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal(
            "The rule 'Other' already covers every page", controller.TempData["NotificationRulesError"]);
    }

    [Fact]
    public async Task Enable_PassesThePostedVersionToTheService()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View(enabled: false));
        _rules.SetEnabledAsync(RuleId, true, "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        await Build().Enable(RuleId, 42u, CancellationToken.None);

        await _rules.Received(1).SetEnabledAsync(RuleId, true, "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Disable_PassesThePostedVersionToTheService()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());

        await Build().Disable(RuleId, 42u, CancellationToken.None);

        await _rules.Received(1).SetEnabledAsync(RuleId, false, "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_PassesThePostedVersionToTheService()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());

        await Build().Delete(RuleId, 42u, CancellationToken.None);

        await _rules.Received(1).DeleteAsync(RuleId, 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Edit_Post_PassesThePostedVersionToTheService()
    {
        _rules.UpdateAsync(RuleId, Arg.Any<NotificationRuleInput>(), "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        await Build().Edit(RuleId, new NotificationRuleFormModel { Name = "X", Version = 42u }, CancellationToken.None);

        await _rules.Received(1).UpdateAsync(
            RuleId, Arg.Any<NotificationRuleInput>(), "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Edit_Post_WhenTheRuleChangedMeanwhile_ShowsTheErrorBanner_AndRedirects()
    {
        _rules.UpdateAsync(RuleId, Arg.Any<NotificationRuleInput>(), "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<NotificationRuleSaveResult>(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Edit(RuleId, new NotificationRuleFormModel { Name = "X", Version = 42u }, CancellationToken.None);

        Assert.Equal("/admin/notifications/rules", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["NotificationRulesError"]);
    }

    [Fact]
    public async Task Enable_WhenTheRuleChangedMeanwhile_ShowsTheErrorBanner_AndRedirects()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View(enabled: false));
        _rules.SetEnabledAsync(RuleId, true, "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<NotificationRuleSaveResult>(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Enable(RuleId, 42u, CancellationToken.None);

        Assert.Equal("/admin/notifications/rules", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["NotificationRulesError"]);
    }

    [Fact]
    public async Task Delete_WhenTheRuleChangedMeanwhile_ShowsTheErrorBanner_AndRedirects()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());
        _rules.DeleteAsync(RuleId, 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Delete(RuleId, 42u, CancellationToken.None);

        Assert.Equal("/admin/notifications/rules", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["NotificationRulesError"]);
    }

    [Fact]
    public async Task Enable_Success_RedirectsWithTheResultBanner_AndNoErrorBanner()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View(enabled: false));
        _rules.SetEnabledAsync(RuleId, true, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        var controller = Build();
        var result = await controller.Enable(RuleId, null, CancellationToken.None);

        Assert.Equal("/admin/notifications/rules", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("Rule 'Page change' turned on", controller.TempData["NotificationRulesResult"]);
        Assert.Null(controller.TempData["NotificationRulesError"]);
    }

    [Fact]
    public async Task Enable_UnknownRule_Returns404_AndChangesNothing()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns((NotificationRuleView?)null);

        var result = await Build().Enable(RuleId, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _rules.DidNotReceiveWithAnyArgs().SetEnabledAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Disable_UnknownRule_Returns404_AndChangesNothing()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns((NotificationRuleView?)null);

        var result = await Build().Disable(RuleId, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _rules.DidNotReceiveWithAnyArgs().SetEnabledAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Disable_RedirectsWithABanner()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());
        _rules.SetEnabledAsync(RuleId, false, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRuleSaveResult { Id = RuleId });

        var controller = Build();
        var result = await controller.Disable(RuleId, null, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal("Rule 'Page change' turned off", controller.TempData["NotificationRulesResult"]);
    }

    [Fact]
    public async Task Delete_UnknownRule_Returns404()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns((NotificationRuleView?)null);

        var result = await Build().Delete(RuleId, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Delete_Known_RedirectsWithABanner()
    {
        _rules.GetAsync(RuleId, Arg.Any<CancellationToken>()).Returns(View());
        _rules.DeleteAsync(RuleId, Arg.Any<uint?>(), Arg.Any<CancellationToken>()).Returns(true);

        var controller = Build();
        var result = await controller.Delete(RuleId, null, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal("Rule 'Page change' deleted", controller.TempData["NotificationRulesResult"]);
    }
}
