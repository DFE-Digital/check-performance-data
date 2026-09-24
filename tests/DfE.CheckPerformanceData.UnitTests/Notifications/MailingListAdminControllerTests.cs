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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class MailingListAdminControllerTests
{
    private static readonly Guid ListId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly IMailingListAdminService _lists = Substitute.For<IMailingListAdminService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    private MailingListAdminController Build()
    {
        _currentUser.UserId.Returns("admin-sub");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.MailingListExport).Returns(true);

        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-sub")], "TestAuth"));

        var controller = new MailingListAdminController(_lists, _settings, _access, _currentUser)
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
    public void Detail_IsNeverCached()
    {
        var method = typeof(MailingListAdminController).GetMethod(nameof(MailingListAdminController.Detail));
        var cache = method!.GetCustomAttribute<ResponseCacheAttribute>();
        Assert.NotNull(cache);
        Assert.True(cache!.NoStore);
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_ShowsEveryListWithItsTotals()
    {
        _lists.GetAllAsync(Arg.Any<CancellationToken>()).Returns([Summary(total: 5)]);

        var result = await Build().Index(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<MailingListIndexViewModel>(view.Model);
        Assert.Equal(5, Assert.Single(model.Lists).TotalMembers);
    }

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
        _lists.CreateAsync("ks4", "KS4", null, "admin-sub", Arg.Any<CancellationToken>())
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
        _lists.CreateAsync("ks4-updates", "KS4 updates", null, "admin-sub", Arg.Any<CancellationToken>())
            .Returns(ListId);
        var controller = Build();

        var result = await controller.Create(
            new MailingListFormViewModel { Key = "KS4 Updates", Name = "KS4 updates" }, CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/lists/ks4-updates", redirect.Url);
        await _lists.Received(1).CreateAsync("ks4-updates", "KS4 updates", null, "admin-sub", Arg.Any<CancellationToken>());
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
        await _lists.DidNotReceiveWithAnyArgs().UpdateAsync(default, default!, default, default, default);
    }

    [Fact]
    public async Task Update_SameKeyInADifferentCase_IsNotAChange()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());
        var controller = Build();

        var result = await controller.Update(
            "ks4", new MailingListFormViewModel { Key = "KS4", Name = "KS4 updates" }, CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).UpdateAsync(ListId, "KS4 updates", null, "admin-sub", Arg.Any<CancellationToken>());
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
        await _lists.Received(1).UpdateAsync(ListId, "New name", "New description", "admin-sub", Arg.Any<CancellationToken>());
    }

    // ── Close / reopen ──────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmClose_RendersTheConfirmation()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(total: 7));

        var result = await Build().ConfirmClose("ks4", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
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

        var result = await controller.Close("ks4", CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).SetActiveAsync(ListId, false, "admin-sub", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reopen_ReopensTheList_AndRedirectsWithABanner()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary(isActive: false));
        var controller = Build();

        var result = await controller.Reopen("ks4", CancellationToken.None);

        Assert.IsType<RedirectResult>(result);
        await _lists.Received(1).SetActiveAsync(ListId, true, "admin-sub", Arg.Any<CancellationToken>());
    }

    // ── Detail ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Detail_UnknownKey_Returns404()
    {
        _lists.GetByKeyAsync("nope", Arg.Any<CancellationToken>()).Returns((MailingListSummary?)null);

        var result = await Build().Detail("nope", new MailingListFilterQuery(), CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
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
    public async Task Detail_InvalidFilter_ShowsErrors_AndQueriesNoMembers()
    {
        _lists.GetByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(Summary());

        var result = await Build().Detail("ks4", new MailingListFilterQuery { La = "9x" }, CancellationToken.None);

        var model = Assert.IsType<MailingListDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotEmpty(model.Errors);
        await _lists.DidNotReceiveWithAnyArgs().GetMembersPageAsync(default, default!, default, default, default);
        await _lists.DidNotReceiveWithAnyArgs().GetFilterOptionsAsync(default, default);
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
}
