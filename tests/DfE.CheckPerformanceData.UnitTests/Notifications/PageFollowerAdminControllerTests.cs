using System.Reflection;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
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
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class PageFollowerAdminControllerTests
{
    private static readonly Guid PageId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid FollowerA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid FollowerB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly IPageFollowerAdminService _service = Substitute.For<IPageFollowerAdminService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly INotificationSendHistory _history = Substitute.For<INotificationSendHistory>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();
    private readonly TempDataDictionary _tempData =
        new(new DefaultHttpContext(), Substitute.For<ITempDataProvider>());

    private PageFollowerAdminController Build(int pageSize = 20, bool canSeeSends = true)
    {
        _currentUser.UserId.Returns("admin-sub");
        _access.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.NotificationSends).Returns(canSeeSends);
        _history.ListAsync(1, 10, PageId, Arg.Any<CancellationToken>()).Returns(new NotificationSendPage([], 0));
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(pageSize);
        _service.ListPagesAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new AdminListPage<PageFollowerPageRow>([], 0, call.ArgAt<int>(1), call.ArgAt<int>(2)));
        _service.GetFollowersAsync(PageId, Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new AdminListPage<PageFollowerRow>([], 0, call.ArgAt<int>(2), call.ArgAt<int>(3)));
        _service.GetPageAsync(PageId, Arg.Any<CancellationToken>())
            .Returns(new PageFollowerPageInfo(PageId, "Attainment 8", "/attainment-8", false, 2));

        var httpContext = new DefaultHttpContext();
        return new PageFollowerAdminController(_service, _settings, _currentUser, _history, _access)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = _tempData,
            Url = new UrlHelper(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()))
        };
    }

    private static MethodInfo[] Actions() => typeof(PageFollowerAdminController)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

    // -- Gates ---------------------------------------------------------------

    [Fact]
    public void ClassGate_IsPageFollowers()
    {
        var gate = typeof(PageFollowerAdminController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.PageFollowers, gate!.SectionKey);
    }

    [Fact]
    public void EveryAction_IsAlsoGatedBySubscribers_BecauseTheListsHoldPersonalData()
    {
        Assert.Equal(4, Actions().Length);

        // An action with no second gate would show follower addresses to a user who holds only
        // the Pages section, so every action must carry it.
        Assert.All(Actions(), m =>
        {
            var gate = m.GetCustomAttribute<RequireAdminSectionAttribute>();
            Assert.NotNull(gate);
            Assert.Equal(AdminNavKeys.Subscribers, gate!.SectionKey);
        });
    }

    [Fact]
    public void EveryAction_IsNotCached_BecauseTheResponsesHoldAddresses()
    {
        Assert.All(Actions(), m =>
        {
            var cache = m.GetCustomAttribute<ResponseCacheAttribute>();
            Assert.NotNull(cache);
            Assert.True(cache!.NoStore);
        });
    }

    [Fact]
    public void Unsubscribe_ChecksTheAntiForgeryToken()
    {
        var method = typeof(PageFollowerAdminController).GetMethod(nameof(PageFollowerAdminController.Unsubscribe))!;
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // -- Index ---------------------------------------------------------------

    [Fact]
    public async Task Index_UsesTheCmsPageLengthSetting_AsThePageSize()
    {
        var controller = Build(pageSize: 7);

        var result = await controller.Index("attain", 3, CancellationToken.None);

        var model = Assert.IsType<PageFollowerListViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(7, model.PageSize);
        Assert.Equal(3, model.Page);
        Assert.Equal("attain", model.Filter);
        await _service.Received(1).ListPagesAsync("attain", 3, 7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_FallsBackToTwentyRows_WhenTheSettingIsNotPositive()
    {
        var controller = Build(pageSize: 0);

        var result = await controller.Index(null, 1, CancellationToken.None);

        Assert.Equal(20, Assert.IsType<PageFollowerListViewModel>(Assert.IsType<ViewResult>(result).Model).PageSize);
    }

    // The service keeps the page at 1 or more (PageFollowerAdminServiceTests). The view shows the
    // page the service gives.
    [Fact]
    public async Task Index_APageBelowOne_ShowsThePageTheServiceGives()
    {
        var controller = Build();
        _service.ListPagesAsync(null, -4, 20, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<PageFollowerPageRow>([], 0, 1, 20));

        var result = await controller.Index(null, -4, CancellationToken.None);

        Assert.Equal(1, Assert.IsType<PageFollowerListViewModel>(Assert.IsType<ViewResult>(result).Model).Page);
    }

    // -- Detail --------------------------------------------------------------

    [Fact]
    public async Task Detail_ReturnsNotFound_ForAnUnknownPage()
    {
        var controller = Build();
        _service.GetPageAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((PageFollowerPageInfo?)null);

        var result = await controller.Detail(Guid.NewGuid(), null, 1, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // The service keeps the page between 1 and the last page. The pager and the return link use
    // the page it shows, not the page asked for.
    [Fact]
    public async Task Detail_PageBeyondTheEnd_ShowsAndLinksTheLastPage()
    {
        var controller = Build(pageSize: 5);
        _service.GetFollowersAsync(PageId, null, 9, 5, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<PageFollowerRow>(
                [new PageFollowerRow(FollowerA, "ann@example.test", "Ann", DateTime.UtcNow)], 6, 2, 5));

        var result = await controller.Detail(PageId, null, 9, CancellationToken.None);

        var followers = Assert.IsType<PageFollowerDetailViewModel>(Assert.IsType<ViewResult>(result).Model).Followers;
        Assert.Equal(2, followers.Page);
        Assert.Equal($"/admin/notifications/pages/{PageId}?page=2", followers.ReturnUrl);
    }

    [Fact]
    public async Task Index_PageBeyondTheEnd_ShowsTheLastPage()
    {
        var controller = Build(pageSize: 5);
        _service.ListPagesAsync(null, 9, 5, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<PageFollowerPageRow>([], 6, 2, 5));

        var result = await controller.Index(null, 9, CancellationToken.None);

        Assert.Equal(2, Assert.IsType<PageFollowerListViewModel>(Assert.IsType<ViewResult>(result).Model).Page);
    }

    [Fact]
    public async Task Detail_BuildsTheSharedPartialModel_WithTheFilterPagingAndReturnUrl()
    {
        var controller = Build(pageSize: 5);
        _service.GetFollowersAsync(PageId, "ann", 2, 5, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<PageFollowerRow>(
                [new PageFollowerRow(FollowerA, "ann@example.test", "Ann", DateTime.UtcNow)], 6, 2, 5));

        var result = await controller.Detail(PageId, "ann", 2, CancellationToken.None);

        var model = Assert.IsType<PageFollowerDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Attainment 8", model.Page.Title);
        var followers = model.Followers;
        Assert.Equal(PageId, followers.PageId);
        Assert.Equal(6, followers.Total);
        Assert.Equal(2, followers.Page);
        Assert.Equal(5, followers.PageSize);
        Assert.Equal("ann", followers.Filter);
        Assert.Single(followers.Rows);
        Assert.Equal($"/admin/notifications/pages/{PageId}", followers.BaseUrl);
        Assert.Equal("", followers.Fragment);
        Assert.Equal($"/admin/notifications/pages/{PageId}?q=ann&page=2", followers.ReturnUrl);
    }

    [Fact]
    public async Task Detail_LoadsTheNewestTenSendsForThePage_WhenTheAdminCanSeeSends()
    {
        var controller = Build();
        var send = new NotificationSendSummary
        {
            Id = Guid.NewGuid(), QueuedAtUtc = DateTime.UtcNow, Subject = "Changed", Kind = "PageChanged",
            RecipientCount = 3, Counts = new NotificationSendCounts(0, 0, 3, 0, 0, 0, new DeliveryBreakdown(3, 0, 0))
        };
        _history.ListAsync(1, 10, PageId, Arg.Any<CancellationToken>())
            .Returns(new NotificationSendPage([send], 14));

        var result = await controller.Detail(PageId, null, 1, CancellationToken.None);

        var model = Assert.IsType<PageFollowerDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.CanSeeSends);
        Assert.Same(send, Assert.Single(model.RecentSends));
        Assert.Equal(14, model.TotalSends);
    }

    [Fact]
    public async Task Detail_DoesNotReadTheSends_WhenTheAdminLacksTheGrant()
    {
        var controller = Build(canSeeSends: false);

        var result = await controller.Detail(PageId, null, 1, CancellationToken.None);

        var model = Assert.IsType<PageFollowerDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanSeeSends);
        Assert.Empty(model.RecentSends);
        await _history.DidNotReceiveWithAnyArgs().ListAsync(default, default, default, default);
    }

    // -- Unsubscribe ---------------------------------------------------------

    [Fact]
    public async Task Unsubscribe_CallsTheService_WithTheSelectedIdsAndTheSignedInUser_ThenRedirectsBack()
    {
        var controller = Build();
        _service.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(2);

        var result = await controller.Unsubscribe(
            PageId, [FollowerA, FollowerB], "/admin/pages/abc/edit?q=x#subscribers", CancellationToken.None);

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal("/admin/pages/abc/edit?q=x#subscribers", redirect.Url);
        await _service.Received(1).UnsubscribeAsync(
            PageId,
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2 && ids.Contains(FollowerA) && ids.Contains(FollowerB)),
            "admin-sub", Arg.Any<CancellationToken>());
        Assert.Equal("2 people no longer follow this page", _tempData[PageFollowerAdminController.ResultBannerKey]);
    }

    [Fact]
    public async Task Unsubscribe_SaysOnePerson_WhenOneWasRemoved()
    {
        var controller = Build();
        _service.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(1);

        await controller.Unsubscribe(PageId, [FollowerA], null, CancellationToken.None);

        Assert.Equal("1 person no longer follows this page", _tempData[PageFollowerAdminController.ResultBannerKey]);
    }

    [Theory]
    [InlineData("https://evil.example/steal")]
    [InlineData("//evil.example/steal")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Unsubscribe_IgnoresAReturnUrlThatIsNotLocal_AndGoesToThePageDetail(string? returnUrl)
    {
        var controller = Build();
        _service.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(1);

        var result = await controller.Unsubscribe(PageId, [FollowerA], returnUrl, CancellationToken.None);

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal($"/admin/notifications/pages/{PageId}", redirect.Url);
    }

    [Fact]
    public async Task Unsubscribe_WithNothingSelected_ChangesNothing_AndSetsAnErrorMessage()
    {
        var controller = Build();

        var result = await controller.Unsubscribe(PageId, [], "/admin/notifications/pages/x", CancellationToken.None);

        Assert.IsType<LocalRedirectResult>(result);
        await _service.DidNotReceiveWithAnyArgs().UnsubscribeAsync(default, default!, default!, default);
        Assert.Equal("Select at least one person to unsubscribe", _tempData[PageFollowerAdminController.ErrorKey]);
        Assert.Null(_tempData[PageFollowerAdminController.ResultBannerKey]);
    }

    [Fact]
    public async Task Unsubscribe_WithANullSelection_IsTheSameAsNothingSelected()
    {
        var controller = Build();

        await controller.Unsubscribe(PageId, null, null, CancellationToken.None);

        await _service.DidNotReceiveWithAnyArgs().UnsubscribeAsync(default, default!, default!, default);
        Assert.NotNull(_tempData[PageFollowerAdminController.ErrorKey]);
    }

    [Fact]
    public async Task Unsubscribe_ReturnsNotFound_ForAnUnknownPage()
    {
        var controller = Build();
        _service.GetPageAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((PageFollowerPageInfo?)null);

        var result = await controller.Unsubscribe(Guid.NewGuid(), [FollowerA], null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _service.DidNotReceiveWithAnyArgs().UnsubscribeAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task Unsubscribe_WhenNobodyWasStillFollowing_SaysSoInsteadOfClaimingSuccess()
    {
        var controller = Build();
        _service.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(0);

        await controller.Unsubscribe(PageId, [FollowerA], null, CancellationToken.None);

        Assert.Null(_tempData[PageFollowerAdminController.ResultBannerKey]);
        Assert.Equal("Those people were not following this page any more", _tempData[PageFollowerAdminController.ErrorKey]);
    }

    // -- List name -------------------------------------------------------------

    [Fact]
    public void ListName_ChecksTheAntiForgeryToken()
    {
        var method = typeof(PageFollowerAdminController).GetMethod(nameof(PageFollowerAdminController.ListName))!;
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
    }

    [Fact]
    public async Task ListName_SavesTheNameAsTheSignedInUser_AndRedirectsBackWithABanner()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, " KS4 followers ", "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.Saved);
        var back = $"/admin/pages/{PageId}/edit#subscribers";

        var result = await controller.ListName(PageId, " KS4 followers ", back, null, CancellationToken.None);

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal(back, redirect.Url);
        Assert.Equal("List name changed to 'KS4 followers'", _tempData[PageFollowerAdminController.ResultBannerKey]);
        Assert.Null(_tempData[PageFollowerAdminController.ErrorKey]);
    }

    [Fact]
    public async Task ListName_PassesThePostedVersionToTheService()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "Newsletter", "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.Saved);

        await controller.ListName(PageId, "Newsletter", null, 42u, CancellationToken.None);

        await _service.Received(1).SetPageListNameAsync(PageId, "Newsletter", "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ListName_WhenTheListChangedMeanwhile_ShowsTheBanner_AndRedirectsBack()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "Newsletter", "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PageListNameResult>(new ConcurrencyConflictException()));
        var back = $"/admin/pages/{PageId}/edit#subscribers";

        var result = await controller.ListName(PageId, "Newsletter", back, 42u, CancellationToken.None);

        Assert.Equal(back, Assert.IsType<LocalRedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, _tempData[PageFollowerAdminController.ErrorKey]);
    }

    [Fact]
    public async Task ListName_Cleared_SaysTheDefaultIsBack()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "", "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.Cleared);

        await controller.ListName(PageId, "", null, null, CancellationToken.None);

        Assert.Equal("The list uses its default name again", _tempData[PageFollowerAdminController.ResultBannerKey]);
    }

    [Fact]
    public async Task ListName_Duplicate_SetsAnErrorThatLinksToTheNameField_AndKeepsWhatWasTyped()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "Newsletter", "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.Duplicate);

        await controller.ListName(PageId, "Newsletter", null, null, CancellationToken.None);

        Assert.Equal(PageFollowerAdminController.ListNameTakenMessage("Newsletter"), _tempData[PageFollowerAdminController.ErrorKey]);
        Assert.Equal(PageFollowerAdminController.ListNameFieldId, _tempData[PageFollowerAdminController.ErrorFieldKey]);
        Assert.Equal("Newsletter", _tempData[PageFollowerAdminController.ListNameAttemptKey]);
        Assert.Null(_tempData[PageFollowerAdminController.ResultBannerKey]);
    }

    [Fact]
    public async Task ListName_TooLong_SetsTheLengthError()
    {
        var controller = Build();
        var longName = new string('x', 201);
        _service.SetPageListNameAsync(PageId, longName, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.TooLong);

        await controller.ListName(PageId, longName, null, null, CancellationToken.None);

        Assert.Equal(PageFollowerAdminController.ListNameTooLongMessage, _tempData[PageFollowerAdminController.ErrorKey]);
        Assert.Equal(PageFollowerAdminController.ListNameFieldId, _tempData[PageFollowerAdminController.ErrorFieldKey]);
    }

    [Fact]
    public async Task ListName_ReturnsNotFound_ForAMissingOrDeletedPage()
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "x", "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.PageNotFound);

        Assert.IsType<NotFoundResult>(await controller.ListName(PageId, "x", null, null, CancellationToken.None));
    }

    [Theory]
    [InlineData("https://evil.example/steal")]
    [InlineData("//evil.example/steal")]
    [InlineData(null)]
    public async Task ListName_IgnoresAReturnUrlThatIsNotLocal_AndGoesToThePageDetail(string? returnUrl)
    {
        var controller = Build();
        _service.SetPageListNameAsync(PageId, "x", "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(PageListNameResult.Saved);

        var result = await controller.ListName(PageId, "x", returnUrl, null, CancellationToken.None);

        var redirect = Assert.IsType<LocalRedirectResult>(result);
        Assert.Equal($"/admin/notifications/pages/{PageId}", redirect.Url);
    }

    [Fact]
    public async Task Detail_PassesTheListName_AndLetsALivePageBeRenamed()
    {
        var controller = Build();
        _service.GetPageListNameAsync(PageId, Arg.Any<CancellationToken>())
            .Returns(new PageListName("Changes to Attainment 8", false));

        var view = Assert.IsType<ViewResult>(await controller.Detail(PageId, null, 1, CancellationToken.None));

        var model = Assert.IsType<PageFollowerDetailViewModel>(view.Model);
        Assert.Equal(new PageListName("Changes to Attainment 8", false), model.Followers.ListName);
        Assert.True(model.Followers.CanRenameList);
    }
}
