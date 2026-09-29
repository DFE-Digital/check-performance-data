using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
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

    public EmailTemplatesAdminControllerTests()
    {
        _currentUser.UserId.Returns("admin-1");
    }

    private EmailTemplatesAdminController Sut(bool canPublish = true)
    {
        _adminAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplatePublish)
            .Returns(canPublish);

        var controller = new EmailTemplatesAdminController(
            _templates, _previews, _adminAccess, _currentUser,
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
    public void PublishRequiresThePublishKeyAsWell()
    {
        var actions = typeof(EmailTemplatesAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        var gated = actions.Where(m => m.GetCustomAttribute<RequireAdminSectionAttribute>() is not null).ToList();
        var publish = Assert.Single(gated);
        Assert.Equal(nameof(EmailTemplatesAdminController.Publish), publish.Name);
        Assert.Equal(AdminNavKeys.NotificationTemplatePublish, publish.GetCustomAttribute<RequireAdminSectionAttribute>()!.SectionKey);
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

    [Fact]
    public async Task Index_ListsTemplates()
    {
        var id = Guid.NewGuid();
        _templates.GetAllAsync(Arg.Any<CancellationToken>()).Returns([Summary(id)]);

        var result = await Sut().Index(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<EmailTemplateIndexViewModel>(view.Model);
        Assert.Single(model.Templates);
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
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAsync(default, default!, default!, default, default);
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
        await _templates.Received(1).SaveDraftAsync(id, "Subject", "Body", "admin-1", Arg.Any<CancellationToken>());
        Assert.Equal("Draft saved.", sut.TempData["EmailTemplateResult"]);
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
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAsync(default, default!, default!, default, default);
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
                Published = Published(subject: "S", body: "B {{UnsubscribeUrl}}")
            });
        _templates.PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish });

        var form = new EmailTemplateEditForm { Subject = "S", Body = "B {{UnsubscribeUrl}}" };
        var sut = Sut();
        var result = await sut.Publish(id, form, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAsync(default, default!, default!, default, default);
        await _templates.Received(1).PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>());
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
                Published = Published(subject: "S", body: "Line 1\nLine 2 {{UnsubscribeUrl}}")
            });
        _templates.PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish });

        var form = new EmailTemplateEditForm { Subject = "S", Body = "Line 1\r\nLine 2 {{UnsubscribeUrl}}" };
        await Sut().Publish(id, form, CancellationToken.None);

        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAsync(default, default!, default!, default, default);
    }

    // ── Publish ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Publish_WithoutAnUnsubscribeLink_IsRefused_AndNothingIsSaved()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft(body: "No link here") });

        var result = await Sut().Publish(id, new EmailTemplateEditForm { Subject = "S", Body = "No link here" }, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message.Contains("{{UnsubscribeUrl}}"));
        await _templates.DidNotReceiveWithAnyArgs().SaveDraftAsync(default, default!, default!, default, default);
        await _templates.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default, default);
    }

    [Fact]
    public async Task Publish_Valid_SavesThenPublishes_InThatOrder()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });
        _templates.PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = 1 });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B {{UnsubscribeUrl}}" };

        var result = await Sut().Publish(id, form, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        Received.InOrder(() =>
        {
            _templates.SaveDraftAsync(id, "S", "B {{UnsubscribeUrl}}", "admin-1", Arg.Any<CancellationToken>());
            _templates.PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Publish_WhenTheServiceRefuses_ShowsItsErrors()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id), Draft = Draft() });
        _templates.PublishDraftAsync(id, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new TemplatePublishOutcome
            {
                Status = TemplatePublishStatus.Invalid,
                Errors = [new TemplateValidationError("Body", "Service-level refusal")]
            });
        var form = new EmailTemplateEditForm { Subject = "S", Body = "B {{UnsubscribeUrl}}" };

        var result = await Sut().Publish(id, form, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateEditViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains(model.Errors, e => e.Message == "Service-level refusal");
    }

    // ── Details ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task SaveDetails_Valid_Redirects()
    {
        var id = Guid.NewGuid();
        _templates.UpdateDetailsAsync(id, "New name", null, "admin-1", Arg.Any<CancellationToken>()).Returns(true);

        var result = await Sut().SaveDetails(id, "New name", null, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/templates/{id}", redirect.Url);
    }

    [Fact]
    public async Task SaveDetails_TooLongName_Redisplays()
    {
        var id = Guid.NewGuid();
        _templates.GetDetailAsync(id, Arg.Any<CancellationToken>())
            .Returns(new EmailTemplateDetail { Summary = Summary(id) });

        var result = await Sut().SaveDetails(id, new string('x', 201), null, CancellationToken.None);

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
        _templates.GetVersionsAsync(id, Arg.Any<CancellationToken>())
            .Returns([Draft(versionId: 2), Draft(versionId: 1)]);

        var result = await Sut().Versions(id, CancellationToken.None);

        var model = Assert.IsType<EmailTemplateVersionsViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.Versions[0].VersionId);
    }

    [Fact]
    public async Task Versions_UnknownTemplate_Is404()
    {
        _templates.GetDetailAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((EmailTemplateDetail?)null);

        var result = await Sut().Versions(Guid.NewGuid(), CancellationToken.None);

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
}
