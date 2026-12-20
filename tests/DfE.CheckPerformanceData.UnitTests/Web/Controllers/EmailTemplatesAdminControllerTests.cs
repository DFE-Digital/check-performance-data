using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class EmailTemplatesAdminControllerTests
{
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();
    private readonly IEmailTemplatePreviewService _previews = Substitute.For<IEmailTemplatePreviewService>();
    private readonly IAdminAccessPolicy _adminAccess = Substitute.For<IAdminAccessPolicy>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();

    public EmailTemplatesAdminControllerTests()
    {
        _templates.ValidateDetails(Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(call => EmailTemplateDetailsRules.Validate(call.ArgAt<string?>(0), call.ArgAt<string?>(1)));
        _currentUser.UserId.Returns("admin-1");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        // The schedule extras come from the service (tested there). The default here is a context
        // worked out from the version, with no warning.
        _templates.GetScheduleContextAsync(
                Arg.Any<Guid>(), Arg.Any<EmailTemplateVersionDto>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var version = call.Arg<EmailTemplateVersionDto>();
                var now = DateTime.UtcNow;
                return new TemplateScheduleContext(
                    now, !version.IsLive && version.PublishFromUtc is { } from && from > now, null);
            });
        _templates.CheckTemplateArchiveAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateArchiveOutcome { Status = TemplateArchiveStatus.Allowed });
    }

    private EmailTemplatesAdminController Sut(bool canPublish = true)
    {
        _adminAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplatePublish)
            .Returns(canPublish);

        var controller = new EmailTemplatesAdminController(
            _templates, _previews, _adminAccess, _currentUser, _settings,
            Options.Create(new NotifySettings { ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString() }));

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin-1") }, "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static EmailTemplateSummary Summary(
        Guid id, string trigger = EmailTemplateTriggers.PagePublished, int? published = null, int latest = 1) => new()
    {
        Id = id, Key = "test-template", Name = "Test template", Description = null, Trigger = trigger,
        PublishedVersion = published, LatestVersion = latest
    };

    private static EmailTemplateVersionDto Draft(
        Guid? id = null, int versionId = 1, string subject = "S", string body = "B", int minorVersion = 0) => new()
    {
        Id = id ?? Guid.NewGuid(), VersionId = versionId, IsLive = false, Subject = subject, Body = body,
        MinorVersion = minorVersion, CreatedAtUtc = DateTime.UtcNow, CreatedBy = "admin"
    };

    // ── Gating: class key and AND-composed publish key ──────────────────────

    [Fact]
    public void TheControllerIsGatedOnTheTemplatesKey()
    {
        var gate = typeof(EmailTemplatesAdminController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationTemplates, gate!.SectionKey);
    }

    [Fact]
    public void PublishAndEveryScheduleAndDeleteAction_RequireThePublishKeyAsWell()
    {
        var actions = typeof(EmailTemplatesAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        var gated = actions.Where(m => m.GetCustomAttribute<RequireAdminSectionAttribute>() is not null).ToList();
        var gatedNames = gated.Select(m => m.Name).ToHashSet();

        Assert.Equal(
            new HashSet<string>
            {
                nameof(EmailTemplatesAdminController.Publish),
                nameof(EmailTemplatesAdminController.SaveAndSchedule),
                nameof(EmailTemplatesAdminController.Schedule),
                nameof(EmailTemplatesAdminController.SaveSchedule),
                nameof(EmailTemplatesAdminController.CancelSchedule),
                nameof(EmailTemplatesAdminController.ConfirmDelete),
                nameof(EmailTemplatesAdminController.Delete),
                nameof(EmailTemplatesAdminController.ConfirmArchiveTemplate),
                nameof(EmailTemplatesAdminController.ArchiveTemplate),
                nameof(EmailTemplatesAdminController.ConfirmRestoreTemplate),
                nameof(EmailTemplatesAdminController.RestoreTemplate)
            },
            gatedNames);

        foreach (var action in gated)
        {
            Assert.Equal(
                AdminNavKeys.NotificationTemplatePublish,
                action.GetCustomAttribute<RequireAdminSectionAttribute>()!.SectionKey);
        }
    }

    private static AuthorizationFilterContext BuildAuthContext(IAdminAccessPolicy policy)
    {
        var services = new ServiceCollection();
        services.AddSingleton(policy);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "u") }, "test"));
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
    }

    [Fact]
    public async Task WithoutThePublishGrant_PublishIs404_WhileTheEditorLoads()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplates).Returns(true);
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplatePublish).Returns(false);

        var classGate = typeof(EmailTemplatesAdminController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var publishGate = typeof(EmailTemplatesAdminController)
            .GetMethod(nameof(EmailTemplatesAdminController.Publish))!
            .GetCustomAttribute<RequireAdminSectionAttribute>()!;

        var editContext = BuildAuthContext(policy);
        await classGate.OnAuthorizationAsync(editContext);
        Assert.Null(editContext.Result);

        var publishContext = BuildAuthContext(policy);
        await classGate.OnAuthorizationAsync(publishContext);
        if (publishContext.Result is null) await publishGate.OnAuthorizationAsync(publishContext);
        Assert.IsType<NotFoundResult>(publishContext.Result);
    }

    [Fact]
    public async Task WithoutThePublishGrant_ScheduleAndDeleteAre404()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplates).Returns(true);
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplatePublish).Returns(false);

        var classGate = typeof(EmailTemplatesAdminController).GetCustomAttribute<RequireAdminSectionAttribute>()!;

        async Task<IActionResult?> RunActionGateAsync(string actionName)
        {
            var gate = typeof(EmailTemplatesAdminController)
                .GetMethod(actionName)!
                .GetCustomAttribute<RequireAdminSectionAttribute>()!;
            var context = BuildAuthContext(policy);
            await classGate.OnAuthorizationAsync(context);
            if (context.Result is null) await gate.OnAuthorizationAsync(context);
            return context.Result;
        }

        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.Schedule)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.SaveSchedule)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.CancelSchedule)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.ConfirmDelete)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.Delete)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.ConfirmArchiveTemplate)));
        Assert.IsType<NotFoundResult>(
            await RunActionGateAsync(nameof(EmailTemplatesAdminController.ArchiveTemplate)));
    }

    [Fact]
    public async Task WithoutTheTemplatesGrant_EveryActionIs404()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(false);

        var classGate = typeof(EmailTemplatesAdminController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var context = BuildAuthContext(policy);

        await classGate.OnAuthorizationAsync(context);

        Assert.IsType<NotFoundResult>(context.Result);
    }

    // ── Index ────────────────────────────────────────────────────────────────

    private static AdminListPage<EmailTemplateSummary> PageOf(params EmailTemplateSummary[] rows) =>
        new(rows, rows.Length, 1, 20);

    [Fact]
    public async Task Index_ListsActiveTemplatesByDefault()
    {
        var id = Guid.NewGuid();
        _templates.GetListAsync(TemplateListFilter.Active, 1, 20, Arg.Any<CancellationToken>())
            .Returns(PageOf(Summary(id)));

        var result = await Sut().Index(null, 1, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateIndexViewModel>(view.Model);
        Assert.Single(model.Templates.Items);
        Assert.Equal(TemplateListFilter.Active, model.Filter);
    }

    [Theory]
    [InlineData("all", TemplateListFilter.All)]
    [InlineData("archived", TemplateListFilter.Archived)]
    [InlineData("active", TemplateListFilter.Active)]
    public async Task Index_AsksForTheChosenFilter(string show, TemplateListFilter expected)
    {
        _templates.GetListAsync(expected, 1, 20, Arg.Any<CancellationToken>())
            .Returns(PageOf(Summary(Guid.NewGuid())));

        var result = await Sut().Index(show, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(expected, model.Filter);
        await _templates.Received(1).GetListAsync(expected, 1, 20, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_WithAnInvalidFilter_FallsBackToActive()
    {
        _templates.GetListAsync(TemplateListFilter.Active, 1, 20, Arg.Any<CancellationToken>())
            .Returns(PageOf());

        var result = await Sut().Index("nonsense", 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(TemplateListFilter.Active, model.Filter);
        await _templates.Received(1).GetListAsync(TemplateListFilter.Active, 1, 20, Arg.Any<CancellationToken>());
    }

    // The service pages and clamps (AdminListPagingTests). The controller passes the page asked for
    // and the CMS:PageLength setting.
    [Theory]
    [InlineData(7)]
    [InlineData(50)]
    public async Task Index_PageSize_ComesFromTheCmsPageLengthSetting(int configured)
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(configured);
        _templates.GetListAsync(TemplateListFilter.All, 3, configured, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<EmailTemplateSummary>([Summary(Guid.NewGuid())], 200, 3, configured));

        var result = await Sut().Index("all", 3, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.Templates.Page);
        Assert.Equal(200, model.Templates.Total);
        Assert.Equal("Showing 200 templates", model.CountText);
        Assert.Equal("/admin/notifications/templates?show=all&page=4", model.PageUrl(4));
    }

    // ── Create ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_WithNoName_ReturnsTheFormWithAnError_AndCreatesNothing()
    {
        var result = await Sut().Create(null, null, EmailTemplateTriggers.PagePublished, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateCreateViewModel>(view.Model);
        var error = Assert.Single(model.Errors, e => e.Message.Contains("name"));
        Assert.Equal("Name", error.Field);
        await _templates.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default!, default, default);
    }

    [Fact]
    public async Task Create_WithAnUnknownTrigger_ReturnsTheFormWithAnError()
    {
        var result = await Sut().Create("Name", null, "NotReal", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateCreateViewModel>(view.Model);
        var error = Assert.Single(model.Errors, e => e.Message.Contains("Select what this email is for"));
        Assert.Equal("Trigger", error.Field);
        await _templates.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default!, default, default);
    }

    [Fact]
    public async Task Create_WithADifferentlyCasedTrigger_StoresTheCanonicalValue()
    {
        var id = Guid.NewGuid();
        _templates.CreateAsync("Name", null, EmailTemplateTriggers.PagePublished, "admin-1", Arg.Any<CancellationToken>())
            .Returns(id);

        // ForTrigger matches case-insensitively, so a crafted lower-case trigger must not be
        // stored verbatim — later equality checks on the trigger compare it exactly.
        await Sut().Create("Name", null, "pagepublished", CancellationToken.None);

        await _templates.Received(1).CreateAsync(
            "Name", null, EmailTemplateTriggers.PagePublished, "admin-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_Valid_RedirectsToTheEditor()
    {
        var id = Guid.NewGuid();
        _templates.CreateAsync("Name", null, EmailTemplateTriggers.PagePublished, "admin-1", Arg.Any<CancellationToken>())
            .Returns(id);

        var result = await Sut().Create("Name", null, EmailTemplateTriggers.PagePublished, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}", redirect.Url);
    }

    // ── Edit ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Edit_UnknownTemplate_Is404()
    {
        _templates.GetDetailAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((EmailTemplateDetail?)null);

        var result = await Sut().Edit(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Edit_ShowsTheDraftWhenThereIsOne_ElseThePublishedWords()
    {
        var id = Guid.NewGuid();
        var draft = Draft(subject: "Draft subject");
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = draft });

        var result = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Draft subject", model.Subject);
    }

    [Fact]
    public async Task Edit_ShowsPublishOnlyToAPublishHolder()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });

        var withoutGrant = await Sut(canPublish: false).Edit(id, CancellationToken.None);
        var withGrant = await Sut(canPublish: true).Edit(id, CancellationToken.None);

        Assert.False(((EmailTemplateEditViewModel)Assert.IsType<ViewResult>(withoutGrant).Model!).CanPublish);
        Assert.True(((EmailTemplateEditViewModel)Assert.IsType<ViewResult>(withGrant).Model!).CanPublish);
    }

    // ── Save ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Save_WithAnUnknownPlaceholder_RedisplaysWithTheErrorAndPersistsNothing()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });

        var result = await Sut().Save(id, new EmailTemplateEditForm { Subject = "S", Body = "{{NotAPlaceholder}}" }, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateEditViewModel>(view.Model);
        Assert.Contains(model.Errors, e => e.Field == "Body" && e.Message.Contains("{{NotAPlaceholder}}"));
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
    }

    [Fact]
    public async Task Save_WithAPlaceholderFromAnotherTrigger_RedisplaysWithTheError()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });

        var result = await Sut().Save(id, new EmailTemplateEditForm { Subject = "S", Body = "{{ListName}}" }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message.Contains("{{ListName}}"));
    }

    [Fact]
    public async Task Save_Valid_SavesAndRedirectsWithABanner()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });

        var sut = Sut();
        var result = await sut.Save(id, new EmailTemplateEditForm { Subject = "Subject", Body = "Body" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}", redirect.Url);
        await _templates.Received(1).SaveDraftAtRevisionAsync(id, "Subject", "Body", "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>());
        Assert.Equal("Draft saved.", sut.TempData["EmailTemplateResult"]);
    }

    // The edit page posts back the revision of the words it showed, so a save from a page another
    // editor has since saved over can be refused.
    [Fact]
    public async Task Edit_ShowsTheRevisionOfTheDraft()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 3, minorVersion: 4) });

        var result = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.RevisionVersion);
        Assert.Equal(4, model.RevisionMinor);
    }

    [Fact]
    public async Task Save_PassesThePostedRevision()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });

        await Sut().Save(id, new EmailTemplateEditForm
        {
            Subject = "Subject", Body = "Body", RevisionVersion = 2, RevisionMinor = 5
        }, CancellationToken.None);

        await _templates.Received(1).SaveDraftAtRevisionAsync(
            id, "Subject", "Body", "admin-1", new TemplateRevision(2, 5), Arg.Any<CancellationToken>());
    }

    // Another editor saved since the page was opened. The page is shown again with this editor's
    // words and the error, and keeps the revision it was opened at, so pressing Save again does not
    // overwrite the other editor's words.
    [Fact]
    public async Task Save_FromAStalePage_ShowsTheEditPageWithAnError_AndKeepsThePostedRevision()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 2, minorVersion: 6) });
        _templates.SaveDraftAtRevisionAsync(id, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
                Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(TemplateSaveStatus.Stale);
        var sut = Sut();

        var result = await sut.Save(id, new EmailTemplateEditForm
        {
            Subject = "Mine", Body = "My body", RevisionVersion = 2, RevisionMinor = 5
        }, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        var model = Assert.IsType<EmailTemplateEditViewModel>(view.Model);
        Assert.Contains(model.Errors, e => e.Field == "Body" && e.Message == TemplateRevisionMessages.StaleSave);
        Assert.Equal("Mine", model.Subject);
        Assert.Equal(2, model.RevisionVersion);
        Assert.Equal(5, model.RevisionMinor);
        Assert.Null(sut.TempData["EmailTemplateResult"]);
    }

    // The save went in and the publish was then refused for a reason of the editor's own. The
    // page shows the revision that save left, so the editor's next save is not refused as stale.
    [Fact]
    public async Task Publish_RefusedAfterTheSave_ForTheEditorsOwnReason_ShowsTheSavedRevision()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 2, minorVersion: 6) });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1",
                Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome
            {
                Status = TemplatePublishStatus.Invalid,
                Errors = [new TemplateValidationError("StartAt", "Some window rule")]
            });

        var result = await Sut().Publish(id, new EmailTemplateEditForm
        {
            Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})", RevisionVersion = 2, RevisionMinor = 5
        }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.RevisionVersion);
        Assert.Equal(6, model.RevisionMinor);
    }

    [Theory]
    [InlineData(TemplateRevisionMessages.StaleSave)]
    [InlineData(TemplateRevisionMessages.ChangedWhilePublishing)]
    public async Task Publish_RefusedBecauseOfAnotherEditor_KeepsThePostedRevision(string message)
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 2, minorVersion: 7) });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1",
                Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome
            {
                Status = TemplatePublishStatus.Invalid,
                Errors = [new TemplateValidationError("Body", message)]
            });

        var result = await Sut().Publish(id, new EmailTemplateEditForm
        {
            Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})", RevisionVersion = 2, RevisionMinor = 5
        }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.RevisionVersion);
        Assert.Equal(5, model.RevisionMinor);
    }

    // A validation error comes before any save, so the page keeps the revision it was opened at.
    // Otherwise a stale page would become current by failing validation once.
    [Fact]
    public async Task Save_WithAValidationError_KeepsThePostedRevision()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 2, minorVersion: 7) });

        var result = await Sut().Save(id, new EmailTemplateEditForm
        {
            Subject = "", Body = "B", RevisionVersion = 2, RevisionMinor = 5
        }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotEmpty(model.Errors);
        Assert.Equal(5, model.RevisionMinor);
    }

    [Fact]
    public async Task Publish_PassesThePostedRevision()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1",
                Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = 1 });

        await Sut().Publish(id, new EmailTemplateEditForm
        {
            Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})", RevisionVersion = 1, RevisionMinor = 2
        }, CancellationToken.None);

        await _templates.Received(1).SaveAndPublishAsync(
            id, "S", "B [stop]({{UnsubscribeUrl}})", "admin-1", new TemplateRevision(1, 2), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Editor_BodyWithBold_ShowsFormattingWarning_AndSaveSucceeds()
    {
        var id = Guid.NewGuid();
        var detail = new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() };
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(detail);

        var saveResult = await Sut().Save(
            id, new EmailTemplateEditForm { Subject = "Subject", Body = "This is **bold**" }, CancellationToken.None);
        Assert.IsType<RedirectResult>(saveResult);

        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(
            new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(body: "This is **bold**") });
        var editResult = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(editResult).Model);
        Assert.Contains(model.MarkdownWarnings, w => w.Contains("bold", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SaveAndPreview_RedirectsToTheDraftsPreview()
    {
        var id = Guid.NewGuid();
        var detail = new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 3) };
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(detail);

        var result = await Sut().SaveAndPreview(id, new EmailTemplateEditForm { Subject = "S", Body = "B" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}/versions/3/preview", redirect.Url);
    }

    private static EmailTemplateVersionDto Published(
        Guid? id = null, int versionId = 1, string subject = "S", string body = "B") => new()
    {
        Id = id ?? Guid.NewGuid(), VersionId = versionId, IsLive = true, Subject = subject, Body = body,
        PublishFromUtc = DateTime.UtcNow.AddMinutes(-1),
        MinorVersion = 0, CreatedAtUtc = DateTime.UtcNow, CreatedBy = "admin",
        PublishedAtUtc = DateTime.UtcNow, PublishedBy = "admin"
    };

    // ── No-change saves and publishes ───────────────────────────────────────

    [Fact]
    public async Task Save_WithNoDraftAndTheSameText_DoesNotCreateADraft()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: 1), Draft = null, Published = Published(subject: "S", body: "B")
            });

        var result = await Sut().Save(id, new EmailTemplateEditForm { Subject = "S", Body = "B" }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
    }

    [Fact]
    public async Task Save_WithNoDraftAndTheSameText_SaysThereAreNoChanges()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: 1), Draft = null, Published = Published(subject: "S", body: "B")
            });

        var sut = Sut();
        var result = await sut.Save(id, new EmailTemplateEditForm { Subject = "S", Body = "B" }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        // "Draft saved." with no draft anywhere sends an administrator to a version history where
        // nothing new exists.
        Assert.Equal("There are no changes to save.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task Publish_WithNoChanges_DoesNotSave_AndSaysNothingToPublish()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: 1), Draft = null,
                Published = Published(subject: "S", body: "B [stop]({{UnsubscribeUrl}})")
            });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" };
        var sut = Sut();
        var result = await sut.Publish(id, form, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().SaveAndPublishAsync(default, default!, default!, default, default(TemplateRevision?), default);
        // A draft another editor started since the page loaded is not theirs to publish.
        await _templates.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default, default);
        Assert.Equal("There are no unpublished changes to publish.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task Publish_WithNoChanges_ButDifferentLineEndings_StillCountsAsUnchanged()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: 1), Draft = null,
                Published = Published(subject: "S", body: "Line 1\nLine 2 [stop]({{UnsubscribeUrl}})")
            });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "Line 1\r\nLine 2 [stop]({{UnsubscribeUrl}})" };
        await Sut().Publish(id, form, CancellationToken.None);

        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
    }

    // ── Publish ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Publish_WithAnUnknownPlaceholder_IsRefused_AndNothingIsSaved()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(body: "Bad {{Nope}}") });

        var result = await Sut().Publish(id, new EmailTemplateEditForm { Subject = "S", Body = "Bad {{Nope}}" }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message.Contains("{{Nope}}"));
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().SaveAndPublishAsync(default, default!, default!, default, default(TemplateRevision?), default);
    }

    [Fact]
    public async Task Publish_Valid_SavesAndPublishesThePostedWordsInOneCall()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });
        _templates.SaveAndPublishAsync(id, "S", "B [stop]({{UnsubscribeUrl}})", "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = 1 });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" };

        var result = await Sut().Publish(id, form, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _templates.Received(1).SaveAndPublishAsync(id, "S", "B [stop]({{UnsubscribeUrl}})", "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>());
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default, default);
    }

    [Fact]
    public async Task Publish_WhenTheServiceRefuses_ShowsItsErrors()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome
            {
                Status = TemplatePublishStatus.Invalid,
                Errors = [new TemplateValidationError("Body", "Service-level refusal")]
            });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" };

        var result = await Sut().Publish(id, form, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message == "Service-level refusal");
    }

    // ── Details ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task SaveDetails_Valid_Redirects()
    {
        var id = Guid.NewGuid();
        _templates.UpdateDetailsAsync(id, "New name", null, "admin-1", Arg.Any<uint?>(), Arg.Any<CancellationToken>()).Returns(true);

        var result = await Sut().SaveDetails(id, "New name", null, null, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}", redirect.Url);
    }

    [Fact]
    public async Task SaveDetails_PassesThePostedVersionToTheService()
    {
        var id = Guid.NewGuid();
        _templates.UpdateDetailsAsync(id, "New name", null, "admin-1", 42u, Arg.Any<CancellationToken>()).Returns(true);

        await Sut().SaveDetails(id, "New name", null, 42u, CancellationToken.None);

        await _templates.Received(1).UpdateDetailsAsync(id, "New name", null, "admin-1", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveDetails_WhenTheTemplateChangedMeanwhile_ShowsTheBanner_AndRedirects()
    {
        var id = Guid.NewGuid();
        _templates.UpdateDetailsAsync(id, "New name", null, "admin-1", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<bool>(new ConcurrencyConflictException()));
        var sut = Sut();

        var result = await sut.SaveDetails(id, "New name", null, 42u, CancellationToken.None);

        Assert.Equal($"/admin/notifications/templates/{id}", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task SaveDetails_TooLongName_Redisplays()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id) });

        var result = await Sut().SaveDetails(id, new string('x', 201), null, null, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateDetailsViewModel>(Assert.IsType<ViewResult>(result).Model);
        var error = Assert.Single(model.Errors);
        Assert.Equal("Name", error.Field);
        await _templates.DidNotReceiveWithAnyArgs().UpdateDetailsAsync(default, default!, default, default, default);
    }

    // ── Versions / Preview ───────────────────────────────────────────────────

    [Fact]
    public async Task Versions_ListsNewestFirst()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        GivenVersionPage(id, Draft(versionId: 2), Draft(versionId: 1));

        var result = await Sut().Versions(id, 1, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateVersionsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.Versions.Items[0].VersionId);
        Assert.Equal(2, model.HighestVersionId);
    }

    private void GivenVersionPage(Guid id, params EmailTemplateVersionDto[] versions) =>
        _templates.GetVersionPageAsync(id, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateVersionPage(
                new AdminListPage<EmailTemplateVersionDto>(versions, versions.Length, 1, 20),
                versions.Length == 0 ? 0 : versions.Max(v => v.VersionId)));

    // Each table asks for its own page, by the CMS:PageLength setting.
    [Fact]
    public async Task Versions_AsksForEachTablesOwnPage_ByThePageLengthSetting()
    {
        var id = Guid.NewGuid();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        GivenVersionPage(id, Draft(versionId: 1));
        var history = new AdminListPage<EmailTemplateHistoryEntry>([], 30, 4, 7);
        _templates.GetHistoryPageAsync(id, 4, 7, Arg.Any<CancellationToken>()).Returns(history);

        var result = await Sut().Versions(id, 3, 4, CancellationToken.None);

        await _templates.Received(1).GetVersionPageAsync(id, 3, 7, Arg.Any<CancellationToken>());
        var model = Assert.IsType<EmailTemplateVersionsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Same(history, model.History);
    }

    [Fact]
    public async Task Versions_UnknownTemplate_Is404()
    {
        _templates.GetDetailAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((EmailTemplateDetail?)null);

        var result = await Sut().Versions(Guid.NewGuid(), 1, 1, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Preview_UnknownVersion_Is404()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns((EmailTemplateVersionDto?)null);

        var result = await Sut().Preview(id, 1, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Preview_RendersWithSampleValues_AndAsksForANotifyPreview()
    {
        var id = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>())
            .Returns(Draft(id: versionId, versionId: 1, minorVersion: 3));
        var composed = new RenderedTemplate { Subject = "Key stage 4 performance tables: what has changed", Body = "B" };
        _templates.RenderVersionAsync(id, 1, Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(composed);
        _previews.PreviewAsync(versionId, 3, EmailTemplateTriggers.PagePublished, composed, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplatePreview { Composed = composed, LiveAvailable = true });

        var result = await Sut().Preview(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplatePreviewViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("Key stage 4 performance tables", model.Preview.Composed.Subject);
        await _previews.Received(1).PreviewAsync(versionId, 3, EmailTemplateTriggers.PagePublished, composed, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Preview_WhenNotifyIsUnavailable_StillReturns200()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1));
        var composed = new RenderedTemplate { Subject = "S", Body = "B" };
        _templates.RenderVersionAsync(id, 1, Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(composed);
        _previews.PreviewAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<RenderedTemplate>(), Arg.Any<CancellationToken>())
            .Returns(new EmailTemplatePreview { Composed = composed, LiveAvailable = false, UnavailableReason = "fake" });

        var result = await Sut().Preview(id, 1, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
    }

    // ── Publish banner ───────────────────────────────────────────────────────

    [Fact]
    public async Task Publish_BannerNamesTheVersionItReplaced()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: 1), Draft = Draft(versionId: 2, body: "B [stop]({{UnsubscribeUrl}})")
            });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = 2 });

        var sut = Sut();
        await sut.Publish(id, new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" }, CancellationToken.None);

        Assert.Equal("Version 2 is now in use. It replaces version 1.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task Publish_WhenNothingWasLiveBefore_DoesNotMentionAReplacedVersion()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id, published: null), Draft = Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})")
            });
        _templates.SaveAndPublishAsync(id, Arg.Any<string>(), Arg.Any<string>(), "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = 1 });

        var sut = Sut();
        await sut.Publish(id, new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" }, CancellationToken.None);

        Assert.Equal("Version 1 is now in use.", sut.TempData["EmailTemplateResult"]);
    }

    // ── Schedule ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task SaveAndSchedule_SavesThenRedirectsToTheDraftsSchedulePage()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(
                new EmailTemplateDetail { Summary = Summary(id), Draft = null, Published = Published(subject: "Old", body: "Old [stop]({{UnsubscribeUrl}})") },
                new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(versionId: 2, body: "New [stop]({{UnsubscribeUrl}})") });

        var result = await Sut().SaveAndSchedule(
            id, new EmailTemplateEditForm { Subject = "New", Body = "New [stop]({{UnsubscribeUrl}})" }, CancellationToken.None);

        await _templates.Received(1).SaveDraftAtRevisionAsync(id, "New", "New [stop]({{UnsubscribeUrl}})", "admin-1", Arg.Any<TemplateRevision?>(), Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}/versions/2/schedule", redirect.Url);
    }

    [Fact]
    public async Task SaveAndSchedule_WithAnUnknownPlaceholder_PersistsNothing()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = null });

        await Sut().SaveAndSchedule(id, new EmailTemplateEditForm { Subject = "S", Body = "{{Nope}}" }, CancellationToken.None);

        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
    }

    [Fact]
    public async Task Schedule_UnknownOrDeletedVersion_Is404()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 9, Arg.Any<CancellationToken>()).Returns((EmailTemplateVersionDto?)null);

        var result = await Sut().Schedule(id, 9, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Schedule_ForANonLiveVersion_StartsWithNeitherRadioSelected()
    {
        // GDS says not to preselect a radio. A fresh GET must not default to "at a date and time"
        // (or any other option) before the administrator has chosen one.
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1));

        var result = await Sut().Schedule(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Form.StartOption);
    }

    [Fact]
    public async Task Schedule_ForTheLiveVersion_OnlyOffersTheEnd()
    {
        var id = Guid.NewGuid();
        var live = Published(versionId: 1);
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(live);
        _templates.GetVersionsAsync(id, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<EmailTemplateVersionDto>)[live]);

        var result = await Sut().Schedule(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsLive);
        // No start option is offered for the version already in use: only its end can change.
        Assert.Null(model.Form.StartOption);
        Assert.Null(model.Form.StartAt);
    }

    [Fact]
    public async Task Schedule_WarnsWhenNothingWouldFollowTheLiveVersion()
    {
        var id = Guid.NewGuid();
        var live = Published(versionId: 1) with { PublishToUtc = DateTime.UtcNow.AddDays(1) };
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(live);
        // The service decides the warning (EmailTemplateScheduleContextTests); the page shows it.
        _templates.GetScheduleContextAsync(id, live, live.PublishToUtc, Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleContext(
                DateTime.UtcNow, false, "No other version will be used after this one stops. Emails will not be sent."));
        var result = await Sut().Schedule(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("No other version will be used after this one stops", model.NoSuccessorWarning);
    }

    [Fact]
    public async Task SaveSchedule_TreatsTheTypedTimeAsUtc()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });

        // A date in British Summer Time: the typed value is UTC, so it is not moved by an hour.
        var bstDate = Enumerable.Range(1, 400)
            .Select(o => DateTime.UtcNow.Date.AddDays(o))
            .First(d => DfE.CheckPerformanceData.Web.Extensions.LondonTime.Zone.IsDaylightSavingTime(d.AddHours(9)));
        var typed = $"{bstDate:yyyy-MM-dd}T09:00";

        var form = new EmailTemplateScheduleForm { StartOption = "at", StartAt = typed };
        await Sut().SaveSchedule(id, 1, form, CancellationToken.None);

        await _templates.Received(1).ScheduleVersionAsync(
            id, 1, new DateTime(bstDate.Year, bstDate.Month, bstDate.Day, 9, 0, 0, DateTimeKind.Utc),
            null, "admin-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveSchedule_PassesThePostedMinorVersionToTheService()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, minorVersion: 4));
        _templates.ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>(), 3)
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });

        await Sut().SaveSchedule(id, 1, new EmailTemplateScheduleForm { StartOption = "now", MinorVersion = 3 }, CancellationToken.None);

        await _templates.Received(1).ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>(), 3);
    }

    [Fact]
    public async Task SaveSchedule_WhenTheWordsChangedMeanwhile_ShowsThePageAgainWithTheCurrentMinorVersion()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, minorVersion: 4));
        _templates.ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>(), 3)
            .Returns(new TemplateScheduleOutcome
            {
                Status = TemplateScheduleStatus.Invalid,
                Errors = [new TemplateValidationError("Body", TemplateRevisionMessages.ChangedWhilePublishing)]
            });

        var result = await Sut().SaveSchedule(
            id, 1, new EmailTemplateScheduleForm { StartOption = "now", MinorVersion = 3 }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(TemplateRevisionMessages.ChangedWhilePublishing, Assert.Single(model.Errors).Message);
        Assert.Equal(4, model.Form.MinorVersion);
    }

    [Fact]
    public async Task SaveSchedule_TheBanner_ShowsTheStartInUtc()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });
        var sut = Sut();

        await sut.SaveSchedule(
            id, 1, new EmailTemplateScheduleForm { StartOption = "at", StartAt = "2036-07-01T09:00" }, CancellationToken.None);

        Assert.Equal("Version 1 will be used from 1 Jul 2036 09:00 UTC.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task SaveSchedule_WithAnUnparseableDate_RedisplaysWithoutCallingTheService()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));

        var form = new EmailTemplateScheduleForm { StartOption = "at", StartAt = "not a date" };
        var result = await Sut().SaveSchedule(id, 1, form, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Field == "StartAt");
        await _templates.DidNotReceiveWithAnyArgs().ScheduleVersionAsync(default, default, default, default, default, default);
    }

    [Fact]
    public async Task SaveSchedule_WhenTheServiceRefuses_ShowsItsErrors()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome
            {
                Status = TemplateScheduleStatus.Invalid,
                Errors = [new TemplateValidationError("StartAt", "refused")]
            });

        var result = await Sut().SaveSchedule(id, 1, new EmailTemplateScheduleForm { StartOption = "now" }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message == "refused");
    }

    [Fact]
    public async Task SaveSchedule_StartNow_PassesNoStart()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });

        await Sut().SaveSchedule(id, 1, new EmailTemplateScheduleForm { StartOption = "now" }, CancellationToken.None);

        await _templates.Received(1).ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData("2031-02-30T09:00")]
    public async Task SaveSchedule_StartNow_IgnoresALeftoverOrUnparseableStartAt(string leftover)
    {
        // The date box stays visible whichever radio is chosen, so "now" can arrive with whatever
        // was typed there earlier. It must not produce an error or leak into the start time.
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });

        var result = await Sut().SaveSchedule(
            id, 1, new EmailTemplateScheduleForm { StartOption = "now", StartAt = leftover }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _templates.Received(1).ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("later")]
    public async Task SaveSchedule_WithNoValidStartOption_GivesOnlyTheStartOptionError(string? option)
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));

        var result = await Sut().SaveSchedule(
            id, 1, new EmailTemplateScheduleForm { StartOption = option, StartAt = "" }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateScheduleViewModel>(Assert.IsType<ViewResult>(result).Model);
        var error = Assert.Single(model.Errors);
        Assert.Equal("StartOption", error.Field);
        await _templates.DidNotReceiveWithAnyArgs().ScheduleVersionAsync(default, default, default, default, default, default);
    }

    [Fact]
    public async Task SaveSchedule_NoChange_RedirectsWithTheInUseBanner_LikeScheduled()
    {
        // A no-JS double submit of "Now" can post twice; the second call reads the version as
        // already live and the service reports NoChange rather than Scheduled. That is still a
        // successful outcome from the admin's point of view — not an error page with no message.
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1, body: "B [stop]({{UnsubscribeUrl}})"));
        _templates.ScheduleVersionAsync(id, 1, null, null, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.NoChange });

        var result = await Sut().SaveSchedule(id, 1, new EmailTemplateScheduleForm { StartOption = "now" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}/versions", redirect.Url);
    }

    [Fact]
    public async Task CancelSchedule_Success_RedirectsWithABanner()
    {
        var id = Guid.NewGuid();
        _templates.CancelScheduleAsync(id, 2, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled });

        var sut = Sut();
        var result = await sut.CancelSchedule(id, 2, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Assert.Equal("The schedule for version 2 has been cancelled.", sut.TempData["EmailTemplateResult"]);
    }

    // ── Delete ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmDelete_ForADeletableVersion_ShowsTheButton()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 3, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 3));
        _templates.CheckDeleteAsync(id, 3, Arg.Any<CancellationToken>())
            .Returns(new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.Deleted });

        var result = await Sut().ConfirmDelete(id, 3, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateDeleteViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(TemplateVersionDeleteStatus.Deleted, model.Check.Status);
    }

    [Fact]
    public async Task ConfirmDelete_ForTheLiveVersion_Is200WithTheReasonAndNoButton()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Published(versionId: 1));
        _templates.CheckDeleteAsync(id, 1, Arg.Any<CancellationToken>())
            .Returns(new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.Refused, Block = TemplateVersionDeleteBlock.IsLive });

        var result = await Sut().ConfirmDelete(id, 1, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateDeleteViewModel>(view.Model);
        Assert.Equal(TemplateVersionDeleteBlock.IsLive, model.Check.Block);
        // The GET shows the refusal as an inset only — the error summary is for a refused POST.
        Assert.False(model.Posted);
    }

    [Fact]
    public async Task Delete_Refused_RedisplaysTheReason()
    {
        var id = Guid.NewGuid();
        _templates.DeleteVersionAsync(id, 1, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateVersionDeleteOutcome
            {
                Status = TemplateVersionDeleteStatus.Refused, Block = TemplateVersionDeleteBlock.UsedBySends, SendCount = 2
            });
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        _templates.GetVersionAsync(id, 1, Arg.Any<CancellationToken>()).Returns(Draft(versionId: 1));

        var result = await Sut().Delete(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateDeleteViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(TemplateVersionDeleteBlock.UsedBySends, model.Check.Block);
        Assert.Equal(2, model.Check.SendCount);
        // A refused POST shows the error summary, unlike the GET.
        Assert.True(model.Posted);
    }

    [Fact]
    public async Task Delete_Success_RedirectsToTheHistoryWithABanner()
    {
        var id = Guid.NewGuid();
        _templates.DeleteVersionAsync(id, 3, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.Deleted });

        var sut = Sut();
        var result = await sut.Delete(id, 3, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}/versions", redirect.Url);
        Assert.Equal("Version 3 deleted.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task Versions_CountsDeletedVersions()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>()).Returns(new EmailTemplateDetail { Summary = Summary(id) });
        GivenVersionPage(id, Draft(versionId: 2));
        _templates.GetDeletedVersionCountAsync(id, Arg.Any<CancellationToken>()).Returns(3);

        var result = await Sut().Versions(id, 1, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateVersionsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.DeletedCount);
    }

    // ── Antiforgery ──────────────────────────────────────────────────────────

    [Fact]
    public void EveryPostAction_HasValidateAntiForgeryToken()
    {
        var postActions = typeof(EmailTemplatesAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null);

        foreach (var action in postActions)
        {
            Assert.True(
                action.GetCustomAttribute<Microsoft.AspNetCore.Mvc.ValidateAntiForgeryTokenAttribute>() is not null,
                $"{action.Name} has no [ValidateAntiForgeryToken].");
        }
    }

    // ── Archive a whole template ──────────────────────────────────────────────

    private void GivenTemplate(Guid id, string name = "Test template")
    {
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id) with { Name = name }, Draft = Draft() });
    }

    private static TemplateArchiveOutcome Allowed() => new() { Status = TemplateArchiveStatus.Allowed };

    private static TemplateArchiveOutcome Refused(params string[] reasons) =>
        new() { Status = TemplateArchiveStatus.Refused, Reasons = reasons };

    [Fact]
    public async Task Edit_WhenTheTemplateCanBeArchived_OffersTheArchiveButton()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);
        _templates.CheckTemplateArchiveAsync(id, Arg.Any<CancellationToken>()).Returns(Allowed());

        var result = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.CanArchiveTemplate);
        Assert.Empty(model.CannotArchiveReasons);
    }

    [Fact]
    public async Task Edit_WhenTheTemplateIsInUse_GivesTheReasonsAndNoButton()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);
        _templates.CheckTemplateArchiveAsync(id, Arg.Any<CancellationToken>())
            .Returns(Refused("It is built in", "The email rule 'Site-wide' uses it"));

        var result = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanArchiveTemplate);
        Assert.Equal(["It is built in", "The email rule 'Site-wide' uses it"], model.CannotArchiveReasons);
    }

    [Fact]
    public async Task Edit_WithoutThePublishGrant_ShowsNothingAboutArchiving()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);
        _templates.CheckTemplateArchiveAsync(id, Arg.Any<CancellationToken>()).Returns(Allowed());

        var result = await Sut(canPublish: false).Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanArchiveTemplate);
        Assert.Empty(model.CannotArchiveReasons);
    }

    [Fact]
    public async Task ConfirmArchiveTemplate_UnknownTemplate_Is404()
    {
        _templates.CheckTemplateArchiveAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateArchiveOutcome { Status = TemplateArchiveStatus.NotFound });

        var result = await Sut().ConfirmArchiveTemplate(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task ConfirmArchiveTemplate_ShowsTheNameAndTheReasonsWhenRefused()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id, "Weekly digest");
        _templates.CheckTemplateArchiveAsync(id, Arg.Any<CancellationToken>()).Returns(Refused("It is built in"));

        var result = await Sut().ConfirmArchiveTemplate(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateArchiveTemplateViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Weekly digest", model.Name);
        Assert.Equal(["It is built in"], model.Reasons);
        Assert.False(model.Posted);
    }

    [Fact]
    public async Task ArchiveTemplate_WhenArchived_GoesBackToTheListWithABanner_AsTheCurrentUser()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id, "Weekly digest");
        _templates.ArchiveTemplateAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateArchiveOutcome { Status = TemplateArchiveStatus.Archived });
        var sut = Sut();

        var result = await sut.ArchiveTemplate(id, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/templates", redirect.Url);
        Assert.Equal("Template 'Weekly digest' archived.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task ArchiveTemplate_WhenItBecameInUse_ReturnsToTheEditPageWithTheReasonsAsErrors()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);
        _templates.ArchiveTemplateAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(Refused("The email rule 'Site-wide' uses it"));
        _templates.CheckTemplateArchiveAsync(id, Arg.Any<CancellationToken>())
            .Returns(Refused("The email rule 'Site-wide' uses it"));

        var result = await Sut().ArchiveTemplate(id, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        var model = Assert.IsType<EmailTemplateEditViewModel>(view.Model);
        var error = Assert.Single(model.Errors);
        Assert.Contains("You cannot archive this template because: ", error.Message);
        Assert.Contains("The email rule 'Site-wide' uses it", error.Message);
        Assert.False(model.CanArchiveTemplate);
    }

    [Fact]
    public async Task ArchiveTemplate_UnknownTemplate_Is404()
    {
        _templates.ArchiveTemplateAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateArchiveOutcome { Status = TemplateArchiveStatus.NotFound });

        var result = await Sut().ArchiveTemplate(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public void ArchiveTemplate_RequiresAnAntiForgeryToken()
    {
        var method = typeof(EmailTemplatesAdminController).GetMethod(nameof(EmailTemplatesAdminController.ArchiveTemplate))!;

        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
    }

    // ── Archived templates: read-only, restorable, with a history ─────────────

    private static readonly DateTime ArchivedAt = new(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc);

    private void GivenArchivedTemplate(Guid id, string name = "Test template")
    {
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail
            {
                Summary = Summary(id) with { Name = name, ArchivedAtUtc = ArchivedAt, ArchivedBy = "someone" },
                Draft = Draft()
            });
        _templates.GetVersionAsync(id, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Draft());
    }

    private async Task AssertRefusedBackToTheReadOnlyPage(Guid id, EmailTemplatesAdminController sut, IActionResult result)
    {
        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}", redirect.Url);
        Assert.False(sut.TempData.ContainsKey("EmailTemplateResult"));
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAtRevisionAsync(default, default!, default!, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().UpdateDetailsAsync(default, default!, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().ScheduleVersionAsync(default, default, default, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().CancelScheduleAsync(default, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().DeleteVersionAsync(default, default, default, default);
        await _templates.DidNotReceiveWithAnyArgs().ArchiveTemplateAsync(default, default, default);
    }

    [Fact]
    public async Task Edit_ForAnArchivedTemplate_IsReadOnlyAndOffersNoArchiveButton()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);

        var result = await Sut().Edit(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsArchived);
        Assert.Equal(ArchivedAt, model.ArchivedAtUtc);
        Assert.Equal("someone", model.ArchivedBy);
        Assert.False(model.CanArchiveTemplate);
        Assert.Empty(model.CannotArchiveReasons);
        await _templates.DidNotReceiveWithAnyArgs().CheckTemplateArchiveAsync(default, default);
    }

    [Fact]
    public async Task EditPost_ForAnArchivedTemplate_SaveAndSaveAndPreview_AreRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B" };
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.Save(id, form, CancellationToken.None));
        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.SaveAndPreview(id, form, CancellationToken.None));
    }

    [Fact]
    public async Task PublishAndSaveAndSchedule_ForAnArchivedTemplate_AreRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B [stop]({{UnsubscribeUrl}})" };
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.Publish(id, form, CancellationToken.None));
        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.SaveAndSchedule(id, form, CancellationToken.None));
    }

    [Fact]
    public async Task SaveDetails_ForAnArchivedTemplate_IsRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.SaveDetails(id, "New name", null, null, CancellationToken.None));
    }

    [Fact]
    public async Task ScheduleAndCancelSchedule_ForAnArchivedTemplate_AreRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.SaveSchedule(
            id, 1, new EmailTemplateScheduleForm { StartOption = "now" }, CancellationToken.None));
        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.CancelSchedule(id, 1, CancellationToken.None));
    }

    [Fact]
    public async Task VersionDelete_ForAnArchivedTemplate_IsRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.Delete(id, 1, CancellationToken.None));
    }

    [Fact]
    public async Task ArchiveTemplate_ForAnAlreadyArchivedTemplate_IsRefused()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var sut = Sut();

        await AssertRefusedBackToTheReadOnlyPage(id, sut, await sut.ArchiveTemplate(id, CancellationToken.None));
    }

    [Fact]
    public async Task TheChangePagesForAnArchivedTemplate_SendYouBackToTheReadOnlyPage()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        var sut = Sut();

        foreach (var result in new[]
                 {
                     await sut.Details(id, CancellationToken.None),
                     await sut.Schedule(id, 1, CancellationToken.None),
                     await sut.ConfirmDelete(id, 1, CancellationToken.None),
                     await sut.ConfirmArchiveTemplate(id, CancellationToken.None)
                 })
        {
            Assert.Equal($"/admin/notifications/templates/{id}", Assert.IsType<RedirectResult>(result).Url);
        }
    }

    [Fact]
    public async Task Versions_ForAnArchivedTemplate_CarriesTheArchiveStateAndTheHistory()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        GivenVersionPage(id, Draft());
        var history = new AdminListPage<EmailTemplateHistoryEntry>(
        [
            new() { OccurredAtUtc = ArchivedAt, Action = EmailTemplateEventActions.Archived, Actor = "someone" }
        ], 1, 1, 20);
        _templates.GetHistoryPageAsync(id, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(history);

        var result = await Sut().Versions(id, 1, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateVersionsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsArchived);
        Assert.Equal("someone", model.ArchivedBy);
        Assert.Equal(history, model.History);
    }

    [Fact]
    public async Task Preview_ForAnArchivedTemplate_StillOpens()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id);
        _templates.RenderVersionAsync(id, 1, Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "S", Body = "B" });
        _previews.PreviewAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<RenderedTemplate>(), Arg.Any<CancellationToken>())
            .Returns(new EmailTemplatePreview { Composed = new RenderedTemplate { Subject = "S", Body = "B" } });

        var result = await Sut().Preview(id, 1, CancellationToken.None);

        var model = Assert.IsType<EmailTemplatePreviewViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsArchived);
        Assert.Equal("someone", model.ArchivedBy);
    }

    // ── Restore ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmRestoreTemplate_ForAnArchivedTemplate_ShowsTheNameToConfirm()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id, "Weekly digest");

        var result = await Sut().ConfirmRestoreTemplate(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateRestoreViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Weekly digest", model.Name);
        Assert.Equal(id, model.Id);
    }

    [Fact]
    public async Task ConfirmRestoreTemplate_ForAnActiveTemplate_GoesToTheEditPage()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);

        var result = await Sut().ConfirmRestoreTemplate(id, CancellationToken.None);

        Assert.Equal($"/admin/notifications/templates/{id}", Assert.IsType<RedirectResult>(result).Url);
    }

    [Fact]
    public async Task ConfirmRestoreTemplate_UnknownTemplate_Is404()
    {
        var result = await Sut().ConfirmRestoreTemplate(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task RestoreTemplate_WhenRestored_GoesToTheEditPageWithABanner_AsTheCurrentUser()
    {
        var id = Guid.NewGuid();
        GivenArchivedTemplate(id, "Weekly digest");
        _templates.RestoreTemplateAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateRestoreOutcome { Status = TemplateRestoreStatus.Restored });
        var sut = Sut();

        var result = await sut.RestoreTemplate(id, CancellationToken.None);

        Assert.Equal($"/admin/notifications/templates/{id}", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("Template 'Weekly digest' restored.", sut.TempData["EmailTemplateResult"]);
    }

    [Fact]
    public async Task RestoreTemplate_ForAnActiveTemplate_RedirectsWithoutABanner()
    {
        var id = Guid.NewGuid();
        GivenTemplate(id);
        _templates.RestoreTemplateAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplateRestoreOutcome { Status = TemplateRestoreStatus.AlreadyActive });
        var sut = Sut();

        var result = await sut.RestoreTemplate(id, CancellationToken.None);

        Assert.Equal($"/admin/notifications/templates/{id}", Assert.IsType<RedirectResult>(result).Url);
        Assert.False(sut.TempData.ContainsKey("EmailTemplateResult"));
    }

    [Fact]
    public async Task RestoreTemplate_UnknownTemplate_Is404()
    {
        _templates.RestoreTemplateAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateRestoreOutcome { Status = TemplateRestoreStatus.NotFound });

        var result = await Sut().RestoreTemplate(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public void RestoreTemplate_IsAPostWithAntiForgery_AndBothRestoreActionsNeedThePublishKey()
    {
        var post = typeof(EmailTemplatesAdminController).GetMethod(nameof(EmailTemplatesAdminController.RestoreTemplate))!;
        var get = typeof(EmailTemplatesAdminController).GetMethod(nameof(EmailTemplatesAdminController.ConfirmRestoreTemplate))!;

        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(post.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(get.GetCustomAttribute<HttpGetAttribute>());
        Assert.Equal(AdminNavKeys.NotificationTemplatePublish, post.GetCustomAttribute<RequireAdminSectionAttribute>()!.SectionKey);
        Assert.Equal(AdminNavKeys.NotificationTemplatePublish, get.GetCustomAttribute<RequireAdminSectionAttribute>()!.SectionKey);
    }

    [Fact]
    public async Task WithoutThePublishGrant_RestoreIs404()
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplates).Returns(true);
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplatePublish).Returns(false);

        foreach (var name in new[]
                 {
                     nameof(EmailTemplatesAdminController.ConfirmRestoreTemplate),
                     nameof(EmailTemplatesAdminController.RestoreTemplate)
                 })
        {
            var gate = typeof(EmailTemplatesAdminController).GetMethod(name)!
                .GetCustomAttribute<RequireAdminSectionAttribute>()!;
            var context = BuildAuthContext(policy);
            await gate.OnAuthorizationAsync(context);
            Assert.IsType<NotFoundResult>(context.Result);
        }
    }
}
