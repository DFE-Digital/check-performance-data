using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationSendsControllerTests
{
    private readonly INotificationSendHistory _history = Substitute.For<INotificationSendHistory>();
    private readonly INotificationOutbox _outbox = Substitute.For<INotificationOutbox>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();

    public NotificationSendsControllerTests()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
    }

    private NotificationSendsController Build(string identityName = "admin-1")
    {
        var controller = new NotificationSendsController(_history, _outbox, _settings, _access);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, identityName)], "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static NotificationSendSummary Send(
        Guid? id = null, DateTime? cancelledAtUtc = null, int waiting = 0, int inFlight = 0, int processed = 5) => new()
        {
            Id = id ?? Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "Page updated", Kind = "PageChanged",
            RecipientCount = waiting + inFlight + processed,
            Counts = new NotificationSendCounts(waiting, inFlight, processed, 0, 0, 0, new DeliveryBreakdown(processed, 0, 0)),
            StoppedAtUtc = cancelledAtUtc
        };

    [Fact]
    public void Controller_IsGatedByTheSendHistorySection()
    {
        var gate = typeof(NotificationSendsController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSends, gate!.SectionKey);
    }

    [Theory]
    [InlineData(nameof(NotificationSendsController.ConfirmStop))]
    [InlineData(nameof(NotificationSendsController.Stop))]
    public void StopActions_AreAdditionallyGatedByTheSendCapability(string methodName)
    {
        var method = typeof(NotificationSendsController).GetMethod(methodName);
        var gate = method!.GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSend, gate!.SectionKey);
    }

    [Theory]
    [InlineData(nameof(NotificationSendsController.Index))]
    [InlineData(nameof(NotificationSendsController.Detail))]
    public void OtherActions_CarryNoMethodLevelGate(string methodName)
    {
        var method = typeof(NotificationSendsController).GetMethod(methodName);
        Assert.Null(method!.GetCustomAttribute<RequireAdminSectionAttribute>());
    }

    [Fact]
    public void Stop_RequiresAntiforgery()
    {
        var method = typeof(NotificationSendsController).GetMethod(nameof(NotificationSendsController.Stop));
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task Index_PageSizeComesFromTheCmsPageLengthSetting()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);
        _history.ListAsync(1, 7, null, Arg.Any<CancellationToken>())
            .Returns(new NotificationSendPage([], 0));

        var result = await Build().Index(null, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationSendsIndexViewModel>(view.Model);
        Assert.Equal(0, model.Page.Total);
        await _history.Received(1).ListAsync(1, 7, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_NonPositivePageLength_FallsBackToTwenty()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(0);
        _history.ListAsync(1, 20, null, Arg.Any<CancellationToken>()).Returns(new NotificationSendPage([], 0));

        await Build().Index(null, null, CancellationToken.None);

        await _history.Received(1).ListAsync(1, 20, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_PageThatIsNotANumber_ShowsPageOne()
    {
        _history.ListAsync(1, 20, null, Arg.Any<CancellationToken>()).Returns(new NotificationSendPage([], 0));

        await Build().Index("not-a-number", null, CancellationToken.None);

        await _history.Received(1).ListAsync(1, 20, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_WithAPageId_FiltersTheHistoryByThatPage_AndOffersThePageOptions()
    {
        var pageId = Guid.NewGuid();
        _history.ListAsync(1, 20, pageId, Arg.Any<CancellationToken>())
            .Returns(new NotificationSendPage([Send()], 1));
        _history.ListPagesWithSendsAsync(Arg.Any<CancellationToken>())
            .Returns([new NotificationSendPageOption(pageId, "Guidance", false)]);

        var result = await Build().Index(null, pageId.ToString(), CancellationToken.None);

        var model = Assert.IsType<NotificationSendsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(pageId, model.PageFilterId);
        Assert.Equal(1, model.Page.Total);
        Assert.Equal(pageId, Assert.Single(model.PageOptions).Id);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Index_WithAGarbledPageId_AppliesNoFilter(string pageId)
    {
        _history.ListAsync(1, 20, null, Arg.Any<CancellationToken>()).Returns(new NotificationSendPage([], 0));

        var result = await Build().Index(null, pageId, CancellationToken.None);

        var model = Assert.IsType<NotificationSendsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.PageFilterId);
        await _history.Received(1).ListAsync(1, 20, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_PageNumberBeyondTheFilteredResults_ClampsWithinTheFilter()
    {
        var pageId = Guid.NewGuid();
        _history.ListAsync(Arg.Any<int>(), 20, pageId, Arg.Any<CancellationToken>())
            .Returns(new NotificationSendPage([], 25));

        await Build().Index("9", pageId.ToString(), CancellationToken.None);

        await _history.Received(1).ListAsync(2, 20, pageId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Detail_CarriesThePageFilterForTheBackLink()
    {
        var pageId = Guid.NewGuid();
        var send = Send();
        _history.GetAsync(send.Id, Arg.Any<CancellationToken>()).Returns(send);
        _history.GetRecipientsAsync(send.Id, Arg.Any<RecipientStateFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new NotificationRecipientPage([], 0));

        var result = await Build().Detail(send.Id, null, null, pageId.ToString(), CancellationToken.None);

        var model = Assert.IsType<NotificationSendDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(pageId, model.PageFilterId);
    }

    [Fact]
    public async Task Detail_UnknownSend_Returns404()
    {
        _history.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((NotificationSendSummary?)null);

        var result = await Build().Detail(Guid.NewGuid(), null, null, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData(true, true, true)]   // granted and stoppable -> offered
    [InlineData(false, true, false)] // not granted -> not offered
    [InlineData(true, false, false)] // granted but nothing to stop -> not offered
    public async Task Detail_OffersStop_OnlyToHoldersOfTheSendCapability_WhileTheSendCanBeStopped(
        bool granted, bool stoppable, bool expected)
    {
        var send = Send(waiting: stoppable ? 3 : 0, processed: stoppable ? 0 : 5);
        _history.GetAsync(send.Id, Arg.Any<CancellationToken>()).Returns(send);
        _history.GetRecipientsAsync(send.Id, Arg.Any<RecipientStateFilter>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new NotificationRecipientPage([], 0));
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationSend).Returns(granted);

        var result = await Build().Detail(send.Id, null, null, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<NotificationSendDetailViewModel>(view.Model);
        Assert.Equal(expected, model.CanStop);
    }

    [Fact]
    public async Task Stop_StopsTheSendAsTheCurrentUser_AndRedirectsToItWithABanner()
    {
        var sendId = Guid.NewGuid();
        _outbox.CancelAsync(sendId, "admin-1", Arg.Any<CancellationToken>())
            .Returns(new SendStopOutcome(SendStopResult.Stopped, 3, 1, 2));

        var controller = Build();
        var result = await controller.Stop(sendId, CancellationToken.None);

        await _outbox.Received(1).CancelAsync(sendId, "admin-1", Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/sends/{sendId}", redirect.Url);
        Assert.Contains("3", (string)controller.TempData["SendHistoryResult"]!);
        Assert.Equal("success", controller.TempData["SendHistoryResultKind"]);
    }

    [Fact]
    public async Task Stop_AlreadyFinished_ExplainsThatThereWasNothingToStop()
    {
        var sendId = Guid.NewGuid();
        _outbox.CancelAsync(sendId, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new SendStopOutcome(SendStopResult.AlreadyFinished, 0, 0, 0));

        var controller = Build();
        await controller.Stop(sendId, CancellationToken.None);

        Assert.Equal("info", controller.TempData["SendHistoryResultKind"]);
        Assert.Contains("already finished", (string)controller.TempData["SendHistoryResult"]!);
    }

    [Fact]
    public async Task Stop_UnknownSend_Returns404()
    {
        _outbox.CancelAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new SendStopOutcome(SendStopResult.NotFound, 0, 0, 0));

        var result = await Build().Stop(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task ConfirmStop_UnknownSend_Returns404()
    {
        _history.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((NotificationSendSummary?)null);

        var result = await Build().ConfirmStop(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task StopGate_HolderOfHistoryButNotSend_Gets404_WhileTheHistoryLetsThemIn()
    {
        var fakeAccess = Substitute.For<IAdminAccessPolicy>();
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationSends).Returns(true);
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationSend).Returns(false);

        var services = new ServiceCollection();
        services.AddSingleton(fakeAccess);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "someone")], "TestAuth"));
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        var classGate = typeof(NotificationSendsController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var classContext = new AuthorizationFilterContext(actionContext, []);
        await classGate.OnAuthorizationAsync(classContext);
        Assert.Null(classContext.Result);

        var stopGate = typeof(NotificationSendsController)
            .GetMethod(nameof(NotificationSendsController.Stop))!.GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var stopContext = new AuthorizationFilterContext(actionContext, []);
        await stopGate.OnAuthorizationAsync(stopContext);
        Assert.IsType<NotFoundResult>(stopContext.Result);
    }

    [Fact]
    public async Task NoGrant_Gets404OnTheHistory()
    {
        var emptyAccess = Substitute.For<IAdminAccessPolicy>();
        emptyAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(false);

        var services = new ServiceCollection();
        services.AddSingleton(emptyAccess);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "someone")], "TestAuth"));
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        var classGate = typeof(NotificationSendsController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var classContext = new AuthorizationFilterContext(actionContext, []);
        await classGate.OnAuthorizationAsync(classContext);

        Assert.IsType<NotFoundResult>(classContext.Result);
    }

    [Fact]
    public async Task ConfirmStop_ASendThatCanNoLongerBeStopped_RedirectsToIt()
    {
        var send = Send(processed: 5);
        _history.GetAsync(send.Id, Arg.Any<CancellationToken>()).Returns(send);

        var result = await Build().ConfirmStop(send.Id, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal($"/admin/notifications/sends/{send.Id}", redirect.Url);
    }
}
