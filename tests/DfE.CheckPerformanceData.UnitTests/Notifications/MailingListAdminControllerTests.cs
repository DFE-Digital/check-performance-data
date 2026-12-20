using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class MailingListAdminControllerTests
{
    private static readonly Guid ListId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly IMailingListAdminService _lists = Substitute.For<IMailingListAdminService>();
    private readonly ISuppressionService _suppressions = Substitute.For<ISuppressionService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    private MailingListAdminController Build()
    {
        _lists.ExportFileName(Arg.Any<string>()).Returns(call => $"mailing-list-{call.Arg<string>()}-20310501-090000.csv");
        // The rules are the service's; the substitute applies them as the service does.
        _lists.ValidateDetails(Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(call => MailingListDetailsRules.Validate(call.ArgAt<string?>(0), call.ArgAt<string?>(1)));
        _currentUser.UserId.Returns("admin-sub");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingListExport).Returns(true);

        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-sub")], "TestAuth"));

        var controller = new MailingListAdminController(_lists, _suppressions, _settings, _access, _currentUser)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static MailingListSummary Summary(
        Guid? id = null, string key = "ks4", string name = "KS4 updates", bool isActive = true,
        int total = 0, int active = 0, int unconfirmed = 0, int last7 = 0, int last30 = 0) => new()
        {
            Id = id ?? ListId, Key = key, Name = name, Description = null, IsActive = isActive,
            ActiveMembers = active, UnconfirmedMembers = unconfirmed, TotalMembers = total,
            JoinedLast7Days = last7, JoinedLast30Days = last30, CreatedAtUtc = DateTime.UtcNow
        };

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void Controller_IsGatedByTheMailingListsSection()
    {
        var gate = typeof(MailingListAdminController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.MailingLists, gate!.SectionKey);
    }

    [Fact]
    public void EveryActionRoute_IsUnderAdminNotificationsLists()
    {
        var routes = typeof(MailingListAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpGetAttribute>().Select(a => a.Template)
                .Concat(m.GetCustomAttributes<HttpPostAttribute>().Select(a => a.Template)))
            .Where(t => t is not null)
            .ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, r => Assert.StartsWith("/admin/notifications/lists", r));
    }

    // Every action's "key" parameter must bind strictly from the route, never from the request
    // body. Without [FromRoute], ASP.NET's default value-provider order lets a posted form field
    // named "Key" (case-insensitive) win over the route segment — Update posts exactly such a
    // field, so a plain `string key` parameter there silently binds to whatever was typed into
    // the form rather than the list in the URL, turning a rejected key-tamper attempt into a 404
    // instead of an error. Caught live, not by a unit test that calls the action directly and so
    // never exercises real model binding.
    [Fact]
    public void EveryKeyParameter_BindsOnlyFromTheRoute()
    {
        var keyParameters = typeof(MailingListAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetParameters())
            .Where(p => p.Name == "key");

        Assert.NotEmpty(keyParameters);
        Assert.All(keyParameters, p => Assert.NotNull(p.GetCustomAttribute<FromRouteAttribute>()));
    }

    [Fact]
    public void EveryPostAction_ValidatesTheAntiforgeryToken()
    {
        var postMethods = typeof(MailingListAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    [Fact]
    public void DetailAndExport_AreNeverCached()
    {
        foreach (var name in new[] { nameof(MailingListAdminController.Detail), nameof(MailingListAdminController.Export) })
        {
            var method = typeof(MailingListAdminController).GetMethod(name);
            var cache = method!.GetCustomAttribute<ResponseCacheAttribute>();
            Assert.True(cache?.NoStore, $"{name} should carry NoStore.");
        }
    }

    [Fact]
    public void Export_IsAdditionallyGatedByTheExportSection()
    {
        var method = typeof(MailingListAdminController).GetMethod(nameof(MailingListAdminController.Export));
        var gate = method!.GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.MailingListExport, gate!.SectionKey);

        var otherMethods = typeof(MailingListAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name != nameof(MailingListAdminController.Export));
        Assert.All(otherMethods, m => Assert.Null(m.GetCustomAttribute<RequireAdminSectionAttribute>()));
    }

    [Fact]
    public async Task ExportGate_HolderOfListsButNotExport_Gets404_WhileTheDetailGateLetsThemIn()
    {
        var fakeAccess = Substitute.For<IAdminAccessPolicy>();
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingLists).Returns(true);
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingListExport).Returns(false);

        var services = new ServiceCollection();
        services.AddSingleton(fakeAccess);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "someone")], "TestAuth"));
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        var classGate = typeof(MailingListAdminController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var classContext = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionContext, []);
        await classGate.OnAuthorizationAsync(classContext);
        Assert.Null(classContext.Result);

        var exportGate = typeof(MailingListAdminController)
            .GetMethod(nameof(MailingListAdminController.Export))!.GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var exportContext = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(actionContext, []);
        await exportGate.OnAuthorizationAsync(exportContext);
        Assert.IsType<NotFoundResult>(exportContext.Result);
    }

    // ── Index ───────────────────────────────────────────────────────────────

    // The service filters (AdminListFilterTests). The controller passes the request on and shows
    // what comes back.
    [Fact]
    public async Task Index_ShowsTheListsTheServiceReturns_WithTheTotals()
    {
        _lists.GetIndexAsync("ks4", true, 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListIndexResult(
                new AdminListPage<MailingListSummary>([Summary(total: 5)], 1, 1, 20), Unfiltered: 30));
        _suppressions.CountAsync(Arg.Any<CancellationToken>()).Returns(3);

        var model = IndexModel(await Build().Index("  ks4 ", true, 1, CancellationToken.None));

        Assert.Equal(5, Assert.Single(model.Lists.Items).TotalMembers);
        Assert.Equal(3, model.SuppressedCount);
        Assert.Equal("ks4", model.Query);
        Assert.True(model.ShowClosed);
        Assert.Equal(30, model.AllListsCount);
    }

    [Fact]
    public async Task Index_WithNoSearch_AsksForOpenListsOnly()
    {
        _lists.GetIndexAsync(null, false, 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListIndexResult(new AdminListPage<MailingListSummary>([], 0, 1, 20), 0));

        var model = IndexModel(await Build().Index(null, false, 1, CancellationToken.None));

        Assert.Null(model.Query);
        Assert.Empty(model.Lists.Items);
    }

    // The service pages and clamps (AdminListPagingTests). The controller passes the page asked for
    // and the CMS:PageLength setting, and the pager links keep the search and the closed filter.
    [Fact]
    public async Task Index_PageSize_ComesFromTheCmsPageLengthSetting_AndThePagerKeepsTheFilter()
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);
        _lists.GetIndexAsync("year 6", true, 2, 7, Arg.Any<CancellationToken>())
            .Returns(new MailingListIndexResult(
                new AdminListPage<MailingListSummary>([Summary(total: 1)], 9, 2, 7), Unfiltered: 30));

        var model = IndexModel(await controller.Index("year 6", true, 2, CancellationToken.None));

        Assert.Equal(2, model.Lists.Page);
        Assert.Equal(2, model.Lists.TotalPages);
        Assert.Equal("/admin/notifications/lists?q=year%206&closed=true&page=1", model.PageUrl(1));
    }

    [Fact]
    public async Task Index_PagerLink_WithNoFilter_CarriesOnlyThePage()
    {
        _lists.GetIndexAsync(null, false, 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListIndexResult(new AdminListPage<MailingListSummary>([], 0, 1, 20), 0));

        var model = IndexModel(await Build().Index(null, false, 1, CancellationToken.None));

        Assert.Equal("/admin/notifications/lists?page=3", model.PageUrl(3));
    }

    private static MailingListIndexViewModel IndexModel(IActionResult result) =>
        Assert.IsType<MailingListIndexViewModel>(Assert.IsType<ViewResult>(result).Model);

    // ── Create ──────────────────────────────────────────────────────────────

    [Fact]
    public void New_Get_RendersTheEditViewInCreateMode()
    {
        var result = Build().New();

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        Assert.True(Assert.IsType<MailingListFormViewModel>(view.Model).IsNew);
    }

    [Fact]
    public async Task Create_BlankName_RedisplaysWithTheNameError_AndCreatesNothing()
    {
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "ks4", Name = "  " }, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Edit", view.ViewName);
        Assert.True(controller.ModelState.ContainsKey(nameof(MailingListFormViewModel.Name)));
        await _lists.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Create_KeyThatNormalisesToNothing_IsRejected()
    {
        var controller = Build();

        await controller.Create(new MailingListFormViewModel { Key = "!!!", Name = "A list" }, CancellationToken.None);

        Assert.True(controller.ModelState.ContainsKey(nameof(MailingListFormViewModel.Key)));
        await _lists.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Create_KeyNew_IsRejectedAsReserved()
    {
        var controller = Build();

        await controller.Create(new MailingListFormViewModel { Key = "new", Name = "A list" }, CancellationToken.None);

        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Key)]!.Errors);
        Assert.Equal(MailingListAdminController.KeyReservedMessage, error.ErrorMessage);
    }

    [Fact]
    public async Task Create_KeyLongerThan100_IsRejected()
    {
        var controller = Build();
        var longKey = new string('a', 101);

        await controller.Create(new MailingListFormViewModel { Key = longKey, Name = "A list" }, CancellationToken.None);

        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Key)]!.Errors);
        Assert.Equal(MailingListAdminController.KeyTooLongMessage, error.ErrorMessage);
    }

    [Fact]
    public async Task Create_TakenKey_RedisplaysWithAnErrorNamingTheKey()
    {
        _lists.CreateAsync("ks4", "KS4", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<CancellationToken>())
            .Returns((Guid?)null);
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "ks4", Name = "KS4" }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Key)]!.Errors);
        Assert.Contains("ks4", error.ErrorMessage);
    }

    [Fact]
    public async Task Create_Success_RedirectsToTheNewListWithABanner()
    {
        _lists.CreateAsync("ks4-updates", "KS4 updates", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<CancellationToken>())
            .Returns(ListId);
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "KS4 Updates", Name = "KS4 updates" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists/ks4-updates", redirect.Url);
        await _lists.Received(1).CreateAsync("ks4-updates", "KS4 updates", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Create_NameAnotherListHas_RedisplaysWithANameError_AndNothingIsCreated()
    {
        _lists.IsNameTakenAsync("KS4 updates", null, Arg.Any<CancellationToken>()).Returns(true);
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "ks4", Name = " KS4 updates " }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Name)]!.Errors);
        Assert.Equal(MailingListAdminController.NameTakenMessage("KS4 updates"), error.ErrorMessage);
        await _lists.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Create_RefusedBecauseTheNameWasTakenMeanwhile_ShowsTheNameError()
    {
        _lists.IsNameTakenAsync("KS4", null, Arg.Any<CancellationToken>()).Returns(false, true);
        _lists.CreateAsync("ks4", "KS4", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<CancellationToken>())
            .Returns((Guid?)null);
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "ks4", Name = "KS4" }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Name)]!.Errors);
        Assert.False(controller.ModelState.ContainsKey(nameof(MailingListFormViewModel.Key)));
    }

    // ── Edit / update ───────────────────────────────────────────────────────

    [Fact]
    public async Task Edit_UnknownKey_Returns404()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        var result = await Build().Edit("nope", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Update_ChangedKey_IsRejectedWithTheReason_AndNothingIsSaved()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Key = "ks5", Name = "KS4 updates" }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Key)]!.Errors);
        Assert.Equal(MailingListAdminController.KeyImmutableMessage, error.ErrorMessage);
        await _lists.DidNotReceiveWithAnyArgs().UpdateAsync(default, default!, default, default, default, default);
    }

    [Fact]
    public async Task Update_PassesThePostedVersionToTheService()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.UpdateAsync(ListId, "KS4 updates", Arg.Any<string?>(), "admin-sub", Arg.Any<NameCollection>(), 42u, Arg.Any<CancellationToken>())
            .Returns(MailingListUpdateResult.Saved);

        await Build().Update(
            "ks4", new MailingListFormViewModel { Key = "ks4", Name = "KS4 updates", Version = 42u }, CancellationToken.None);

        await _lists.Received(1).UpdateAsync(
            ListId, "KS4 updates", Arg.Any<string?>(), "admin-sub", Arg.Any<NameCollection>(), 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_WhenTheListChangedMeanwhile_ShowsTheBanner_AndRedirectsToTheList()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.UpdateAsync(ListId, "KS4 updates", Arg.Any<string?>(), "admin-sub", Arg.Any<NameCollection>(), 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MailingListUpdateResult>(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Key = "ks4", Name = "KS4 updates", Version = 42u }, CancellationToken.None);

        Assert.Equal("/admin/notifications/lists/ks4", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["MailingListsResult"]);
    }

    [Fact]
    public async Task Edit_Get_CarriesTheVersionFromTheSummary()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary() with { Version = 17 });

        var result = await Build().Edit("ks4", CancellationToken.None);

        Assert.Equal(17u, Assert.IsType<MailingListFormViewModel>(Assert.IsType<ViewResult>(result).Model).Version);
    }

    [Fact]
    public async Task Update_SameKeyInADifferentCase_IsNotAChange()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Key = "KS4", Name = "KS4 updates" }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).UpdateAsync(ListId, "KS4 updates", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_Success_SavesNameAndDescription_AndRedirects()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Name = "New name", Description = "New description" },
            CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists/ks4", redirect.Url);
        await _lists.Received(1).UpdateAsync(ListId, "New name", "New description", "admin-sub", Arg.Any<NameCollection>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(NameCollection.None)]
    [InlineData(NameCollection.Optional)]
    [InlineData(NameCollection.Required)]
    public async Task Create_PassesTheChosenNameCollectionToTheService(NameCollection chosen)
    {
        _lists.CreateAsync("ks4", "KS4", null, "admin-sub", chosen, Arg.Any<CancellationToken>()).Returns(ListId);

        await Build().Create(
            new MailingListFormViewModel { Key = "ks4", Name = "KS4", NameCollection = chosen }, CancellationToken.None);

        await _lists.Received(1).CreateAsync("ks4", "KS4", null, "admin-sub", chosen, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(NameCollection.None)]
    [InlineData(NameCollection.Optional)]
    [InlineData(NameCollection.Required)]
    public async Task Update_PassesTheChosenNameCollectionToTheService(NameCollection chosen)
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());

        await Build().Update(
            "ks4", new MailingListFormViewModel { Name = "KS4 updates", NameCollection = chosen }, CancellationToken.None);

        await _lists.Received(1).UpdateAsync(ListId, "KS4 updates", null, "admin-sub", chosen, Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(NameCollection.Optional)]
    [InlineData(NameCollection.Required)]
    public async Task Edit_ShowsTheListsCurrentNameCollection(NameCollection current)
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary() with { NameCollection = current });

        var result = await Build().Edit("ks4", CancellationToken.None);

        var model = Assert.IsType<MailingListFormViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(current, model.NameCollection);
    }

    // ── Close / reopen ──────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmClose_RendersTheConfirmation()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(total: 7));

        var result = await Build().ConfirmClose("ks4", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        // The action is ConfirmClose but the view file is Close.cshtml — pin the explicit name so
        // this can't regress to MVC's by-convention "ConfirmClose.cshtml", which does not exist.
        Assert.Equal("Close", view.ViewName);
        var model = Assert.IsType<MailingListCloseViewModel>(view.Model);
        Assert.Equal(7, model.TotalMembers);
    }

    [Fact]
    public async Task ConfirmClose_AlreadyClosed_RedirectsToTheList()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(isActive: false));

        var result = await Build().ConfirmClose("ks4", CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists/ks4", redirect.Url);
    }

    [Fact]
    public async Task Close_ClosesTheList_AndRedirectsWithABanner()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Close("ks4", null, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).SetActiveAsync(ListId, false, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reopen_ReopensTheList_AndRedirectsWithABanner()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(isActive: false));
        var controller = Build();

        var result = await controller.Reopen("ks4", null, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).SetActiveAsync(ListId, true, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Close_PassesThePostedVersionToTheService()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());

        await Build().Close("ks4", 42u, CancellationToken.None);

        await _lists.Received(1).SetActiveAsync(ListId, false, "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reopen_PassesThePostedVersionToTheService()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(isActive: false));

        await Build().Reopen("ks4", 42u, CancellationToken.None);

        await _lists.Received(1).SetActiveAsync(ListId, true, "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Close_WhenTheListChangedMeanwhile_ShowsTheBanner_AndRedirectsToTheList()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.SetActiveAsync(ListId, false, "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Close("ks4", 42u, CancellationToken.None);

        Assert.Equal("/admin/notifications/lists/ks4", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["MailingListsResult"]);
    }

    [Fact]
    public async Task ConfirmClose_CarriesTheListVersion()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary() with { Version = 17 });

        var result = await Build().ConfirmClose("ks4", CancellationToken.None);

        Assert.Equal(17u, Assert.IsType<MailingListCloseViewModel>(Assert.IsType<ViewResult>(result).Model).Version);
    }

    [Fact]
    public async Task ConfirmDelete_CarriesTheListVersion()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary() with { Version = 17 });

        var result = await Build().ConfirmDelete("ks4", CancellationToken.None);

        Assert.Equal(17u, Assert.IsType<MailingListDeleteViewModel>(Assert.IsType<ViewResult>(result).Model).Version);
    }

    [Fact]
    public async Task Delete_PassesThePostedVersionToTheService()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());

        await Build().Delete("ks4", 0, 42u, CancellationToken.None);

        await _lists.Received(1).DeleteAsync(ListId, "admin-sub", 42u, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_WhenTheListChangedMeanwhile_ShowsTheBanner_AndRedirectsToTheList()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.DeleteAsync(ListId, "admin-sub", 42u, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new ConcurrencyConflictException()));
        var controller = Build();

        var result = await controller.Delete("ks4", 0, 42u, CancellationToken.None);

        Assert.Equal("/admin/notifications/lists/ks4", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(AdminConcurrency.Message, controller.TempData["MailingListsResult"]);
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmDelete_RendersTheConfirmation()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(total: 7));

        var result = await Build().ConfirmDelete("ks4", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Delete", view.ViewName);
        var model = Assert.IsType<MailingListDeleteViewModel>(view.Model);
        Assert.Equal("ks4", model.Key);
        Assert.Equal("KS4 updates", model.Name);
        Assert.Equal(7, model.TotalMembers);
    }

    [Fact]
    public async Task ConfirmDelete_UnknownKey_Returns404()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        Assert.IsType<NotFoundResult>(await Build().ConfirmDelete("nope", CancellationToken.None));
    }

    [Fact]
    public async Task ConfirmDelete_AClosedListCanBeDeletedToo()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(isActive: false));

        Assert.IsType<ViewResult>(await Build().ConfirmDelete("ks4", CancellationToken.None));
    }

    [Fact]
    public async Task Delete_DeletesTheList_AndRedirectsToTheIndexWithABanner()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Delete("ks4", 0, null, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists", redirect.Url);
        await _lists.Received(1).DeleteAsync(ListId, "admin-sub", Arg.Any<uint?>(), Arg.Any<CancellationToken>());
        Assert.Equal("'KS4 updates' has been deleted.", controller.TempData["MailingListsResult"]);
    }

    [Fact]
    public async Task Delete_WhenPeopleJoinedAfterThePageLoaded_DeletesNothing_AndShowsTheNewCount()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(total: 9));

        var result = await Build().Delete("ks4", 7, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Delete", view.ViewName);
        var model = Assert.IsType<MailingListDeleteViewModel>(view.Model);
        Assert.Equal(9, model.TotalMembers);
        Assert.True(model.CountChanged);
        await _lists.DidNotReceive().DeleteAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_WithNoCountFromTheForm_DeletesNothing()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(total: 0));

        var result = await Build().Delete("ks4", null, null, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        await _lists.DidNotReceive().DeleteAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_UnknownKey_Returns404_AndDeletesNothing()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        var result = await Build().Delete("nope", 0, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _lists.DidNotReceive().DeleteAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Delete_PostRequiresAnAntiForgeryToken()
    {
        var method = typeof(MailingListAdminController).GetMethod(nameof(MailingListAdminController.Delete))!;
        Assert.NotNull(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.ValidateAntiForgeryTokenAttribute>());
    }

    // ── Detail ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Detail_UnknownKey_Returns404()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        var result = await Build().Detail("nope", new MailingListFilterQuery(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detail_CarriesTheSubscribersGrant(bool granted)
    {
        _access.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.Subscribers).Returns(granted);
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });

        var result = await Build().Detail("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(granted, model.CanOpenSubscribers);
    }

    [Fact]
    public async Task Detail_PassesTheParsedFilterAndPageToTheService()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 2, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });

        await Build().Detail("ks4", new MailingListFilterQuery { La = "933", Page = "2" }, CancellationToken.None);

        await _lists.Received(1).GetMembersPageAsync(
            ListId, Arg.Is<MailingListMemberFilter>(f => f.LocalAuthority == "933"), 2, 20, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Detail_PageSize_ComesFromTheCmsPageLengthSetting()
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 7, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });

        var result = await controller.Detail("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(7, model.PageSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Detail_NonPositivePageLength_FallsBackToTwenty(int configured)
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(configured);
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });

        var result = await controller.Detail("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(20, model.PageSize);
    }

    [Fact]
    public async Task Detail_LargePageLength_IsNotClamped()
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(500);
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 500, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });

        var result = await controller.Detail("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(500, model.PageSize);
    }

    [Fact]
    public async Task Detail_PageBeyondTheEnd_ShowsTheLastPage()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 9, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 5 });
        var member = new MailingListMember
        {
            Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false
        };
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [member], Total = 5 });

        var result = await Build().Detail("ks4", new MailingListFilterQuery { Page = "9" }, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(1, model.Page);
        Assert.Single(model.Members);
    }

    [Fact]
    public async Task Detail_OverflowingPageNumber_ShowsTheLastPage()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        var member = new MailingListMember
        {
            Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false
        };
        // A page number large enough to overflow int arithmetic in a naive (page - 1) * pageSize must
        // still land on the real last page rather than wrapping into a negative skip.
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<int>(), 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 65 });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 4, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [member], Total = 65 });

        var result = await Build().Detail("ks4", new MailingListFilterQuery { Page = "107374184" }, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(4, model.Page);
        Assert.Single(model.Members);
    }

    [Fact]
    public async Task Detail_InvalidFilter_ShowsErrors_AndQueriesNoMembers()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());

        var result = await Build().Detail("ks4", new MailingListFilterQuery { La = "9x" }, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotEmpty(model.Errors);
        await _lists.DidNotReceiveWithAnyArgs().GetMembersPageAsync(default, default!, default, default, default);
    }

    [Fact]
    public async Task Detail_InvalidFilter_StillOffersTheFilterOptions()
    {
        // An admin fixing one bad field should not also see every other select collapse to "Any"
        // while they do it.
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = ["11"], LocalAuthorities = ["933"] });

        var result = await Build().Detail("ks4", new MailingListFilterQuery { La = "9x" }, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotEmpty(model.Errors);
        Assert.Equal(["11"], model.FilterOptions.OrganisationTypeIds);
        Assert.Equal(["933"], model.FilterOptions.LocalAuthorities);
    }

    [Fact]
    public async Task Detail_WithoutTheExportGrant_RendersMembersButNoExport()
    {
        var controller = Build();
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingListExport).Returns(false);
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        var member = new MailingListMember
        {
            Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false
        };
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [member], Total = 1 });

        var result = await controller.Detail("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanExport);
        Assert.Single(model.Members);
    }

    [Fact]
    public async Task Detail_WithTheExportGrant_ExportUrlCarriesTheScreenFilters()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.GetFilterOptionsAsync(ListId, Arg.Any<CancellationToken>())
            .Returns(new MailingListFilterOptions { OrganisationTypeIds = [], LocalAuthorities = [] });
        _lists.GetMembersPageAsync(ListId, Arg.Any<MailingListMemberFilter>(), 1, 20, Arg.Any<CancellationToken>())
            .Returns(new MailingListMemberPage { Members = [], Total = 0 });
        var query = new MailingListFilterQuery { La = "933" };

        var result = await Build().Detail("ks4", query, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("/admin/notifications/lists/ks4/export.csv" + query.ToQueryString(), model.ExportUrl);
    }

    // ── Export ──────────────────────────────────────────────────────────────

    private static async IAsyncEnumerable<MailingListMember> Members(params MailingListMember[] members)
    {
        foreach (var member in members)
        {
            yield return member;
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task Export_RecordsTheAuditBeforeStreaming()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(0);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members());

        await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        Received.InOrder(() =>
        {
            _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>());
            _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>());
        });
    }

    // The file holds personal data, so the filter the admin applied is the filter that is audited
    // and the filter that is streamed: both calls get the same, parsed one.
    [Fact]
    public async Task Export_AuditsAndStreamsTheFilterTheAdminApplied()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(0);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members());
        var query = new MailingListFilterQuery { La = "933", Q = "oak", Seen = "30" };
        Assert.True(query.TryParse(out var expected, out _));

        await Build().Export("ks4", query, CancellationToken.None);

        Assert.Equal("933", expected.LocalAuthority);
        await _lists.Received(1).RecordExportAsync(ListId, expected, "admin-sub", Arg.Any<CancellationToken>());
        _lists.Received(1).StreamMembersAsync(ListId, expected, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Export_WithNoFilter_AuditsAndStreamsTheDefaultFilter()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(0);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members());

        await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        await _lists.Received(1).RecordExportAsync(ListId, new MailingListMemberFilter(), "admin-sub", Arg.Any<CancellationToken>());
        _lists.Received(1).StreamMembersAsync(ListId, new MailingListMemberFilter(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Export_WhenTheAuditFails_NothingIsStreamed()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None));

        _lists.DidNotReceiveWithAnyArgs().StreamMembersAsync(default, default!, default);
    }

    [Fact]
    public async Task Export_UnknownKey_Returns404_AndAuditsNothing()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        var result = await Build().Export("nope", new MailingListFilterQuery(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _lists.DidNotReceiveWithAnyArgs().RecordExportAsync(default, default!, default, default);
    }

    [Fact]
    public async Task Export_InvalidFilter_RedirectsToTheListWithTheSameQuery_AndAuditsNothing()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var query = new MailingListFilterQuery { La = "9x" };

        var result = await Build().Export("ks4", query, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists/ks4" + query.ToQueryString(), redirect.Url);
        await _lists.DidNotReceiveWithAnyArgs().RecordExportAsync(default, default!, default, default);
    }

    [Fact]
    public async Task Export_WritesABomHeaderAndOneRowPerMember()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(2);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members(
                new MailingListMember { Email = "a@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false },
                new MailingListMember { Email = "b@school.test", JoinedAtUtc = DateTime.UtcNow, Confirmed = true, Suppressed = false }));

        var result = await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var httpContext = new DefaultHttpContext();
        var body = new MemoryStream();
        httpContext.Response.Body = body;
        await result.ExecuteResultAsync(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()));

        Assert.StartsWith("text/csv", httpContext.Response.ContentType);
        Assert.Contains("attachment; filename=\"mailing-list-ks4-", httpContext.Response.Headers["Content-Disposition"].ToString());
        Assert.Equal("no-store", httpContext.Response.Headers["Cache-Control"].ToString());

        var bytes = body.ToArray();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Equal(3, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task Export_WhenCacheControlIsAlreadySetByTheResponseCacheAttribute_DoesNotAppendASecondValue()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(0);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members());

        var result = await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var httpContext = new DefaultHttpContext();
        var body = new MemoryStream();
        httpContext.Response.Body = body;
        // [ResponseCache(NoStore = true)] on the action has already written its own value by the
        // time ExecuteResultAsync runs in the real pipeline; simulated here rather than run through
        // the filter, since that is what an Append (as opposed to an assignment) would double up.
        httpContext.Response.Headers.CacheControl = "no-cache, no-store";

        await result.ExecuteResultAsync(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()));

        Assert.Single(httpContext.Response.Headers.CacheControl);
    }

    [Fact]
    public async Task Export_NeutralisesAFormulaInTheStreamedFile()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(1);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members(new MailingListMember
            {
                Email = "a@school.test", DisplayName = "=SUM(A1)", JoinedAtUtc = DateTime.UtcNow,
                Confirmed = true, Suppressed = false
            }));

        var result = await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var httpContext = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await result.ExecuteResultAsync(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()));

        httpContext.Response.Body.Position = 0;
        var text = await new StreamReader(httpContext.Response.Body).ReadToEndAsync();
        Assert.Contains("'=SUM(A1)", text);
        Assert.DoesNotContain(",=SUM", text);
    }

    [Fact]
    public async Task Export_LeavesTheResponseBodyOpen()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.RecordExportAsync(ListId, Arg.Any<MailingListMemberFilter>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(0);
        _lists.StreamMembersAsync(ListId, Arg.Any<MailingListMemberFilter>(), Arg.Any<CancellationToken>())
            .Returns(Members());

        var result = await Build().Export("ks4", new MailingListFilterQuery(), CancellationToken.None);

        var httpContext = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await result.ExecuteResultAsync(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()));

        Assert.True(httpContext.Response.Body.CanWrite);
    }

    // ── List names are unique ───────────────────────────────────────────────

    [Fact]
    public async Task Update_NewNameAnotherListHas_RedisplaysWithANameError_AndNothingIsSaved()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.IsNameTakenAsync("Changes to Home", ListId, Arg.Any<CancellationToken>()).Returns(true);
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Name = "Changes to Home" }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        var error = Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Name)]!.Errors);
        Assert.Equal(MailingListAdminController.NameTakenMessage("Changes to Home"), error.ErrorMessage);
        await _lists.DidNotReceiveWithAnyArgs().UpdateAsync(default, default!, default, default, default, default);
    }

    [Fact]
    public async Task Update_UnchangedName_IsSavedWithoutAskingWhetherItIsTaken()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(name: "KS4 updates"));
        _lists.IsNameTakenAsync(Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(true);
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Name = "ks4 UPDATES " }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.DidNotReceiveWithAnyArgs().IsNameTakenAsync(default!, default, default);
    }

    [Fact]
    public async Task Update_RefusedByTheServiceBecauseTheNameWasTaken_ShowsTheNameError()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        _lists.UpdateAsync(ListId, "Other", null, "admin-sub", Arg.Any<NameCollection>(), Arg.Any<uint?>(), Arg.Any<CancellationToken>())
            .Returns(MailingListUpdateResult.NameTaken);
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Name = "Other" }, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        Assert.Single(controller.ModelState[nameof(MailingListFormViewModel.Name)]!.Errors);
    }
}
