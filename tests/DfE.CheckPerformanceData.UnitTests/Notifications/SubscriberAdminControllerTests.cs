using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriberAdminControllerTests
{
    private static readonly Guid SubscriberId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly ISubscriberDirectory _directory = Substitute.For<ISubscriberDirectory>();
    private readonly ISuppressionService _suppressions = Substitute.For<ISuppressionService>();
    private readonly ISubscriberErasureService _erasure = Substitute.For<ISubscriberErasureService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IMailingListMembershipAdminService _memberships = Substitute.For<IMailingListMembershipAdminService>();
    private readonly IPageFollowerAdminService _followers = Substitute.For<IPageFollowerAdminService>();

    private SubscriberAdminController Build()
    {
        _currentUser.UserId.Returns("admin-sub");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);

        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "admin-sub")], "TestAuth"));

        var controller = new SubscriberAdminController(_directory, _suppressions, _erasure, _settings, _access, _currentUser, _memberships, _followers)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static SubscriberPerson Person(string email = "person@example.test") => new(
        email, [], new([], 0, 1, 20), new([], 0, 1, 20), [], SubscriberStatus.CanBeEmailed, null, null, 0);

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void ClassGate_IsSubscribers()
    {
        var gate = typeof(SubscriberAdminController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.Subscribers, gate!.SectionKey);
    }

    [Fact]
    public void Erase_Actions_AreAlsoGatedBySubscriberErase()
    {
        var eraseMethods = new[]
        {
            typeof(SubscriberAdminController).GetMethod(nameof(SubscriberAdminController.ConfirmErase))!,
            typeof(SubscriberAdminController).GetMethod(nameof(SubscriberAdminController.Erase))!
        };

        Assert.All(eraseMethods, m =>
        {
            var gate = m.GetCustomAttribute<RequireAdminSectionAttribute>();
            Assert.NotNull(gate);
            Assert.Equal(AdminNavKeys.SubscriberErase, gate!.SectionKey);
        });
    }

    [Theory]
    [InlineData(nameof(SubscriberAdminController.RemoveFromList), AdminNavKeys.MailingLists)]
    [InlineData(nameof(SubscriberAdminController.StopFollowing), AdminNavKeys.PageFollowers)]
    public void RemovingASubscription_IsAlsoGatedByTheSectionThatOwnsIt(string action, string section)
    {
        // The same rule as the Mailing lists and Pages sections, where these removals also live:
        // the Subscribers grant alone lets an admin see the person, not change their subscriptions.
        var gate = typeof(SubscriberAdminController).GetMethod(action)!
            .GetCustomAttribute<RequireAdminSectionAttribute>();

        Assert.NotNull(gate);
        Assert.Equal(section, gate!.SectionKey);
    }

    [Fact]
    public void EveryIdParameter_BindsOnlyFromTheRoute()
    {
        var idParameters = typeof(SubscriberAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetParameters())
            .Where(p => p.Name == "id");

        Assert.NotEmpty(idParameters);
        Assert.All(idParameters, p => Assert.NotNull(p.GetCustomAttribute<FromRouteAttribute>()));
    }

    [Fact]
    public void EveryPost_ValidatesTheAntiforgeryToken()
    {
        var postMethods = typeof(SubscriberAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    [Fact]
    public void EveryAction_IsNoStore()
    {
        var actions = typeof(SubscriberAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpGetAttribute>() is not null
                     || m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(actions);
        Assert.All(actions, m =>
        {
            var cache = m.GetCustomAttribute<ResponseCacheAttribute>();
            Assert.NotNull(cache);
            Assert.True(cache!.NoStore);
        });
    }

    // ── Search ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_Blank_ListsEveryone_AtTheConfiguredPageSize()
    {
        _directory.SearchAsync(null, 1, 7, Arg.Any<CancellationToken>())
            .Returns(new SubscriberSearchPage([], 15));
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);

        var result = await controller.Index(null, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSearchViewModel>(view.Model);
        Assert.Equal(7, model.PageSize);
        Assert.Equal(15, model.Total);
        await _directory.Received(1).SearchAsync(null, 1, 7, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Index_UnsetPageLength_FallsBackToTwenty(int configured)
    {
        _directory.SearchAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new SubscriberSearchPage([], 0));
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(configured);

        await controller.Index("smith", "2", CancellationToken.None);

        await _directory.Received(1).SearchAsync("smith", 2, 20, Arg.Any<CancellationToken>());
    }

    // The directory keeps the page between 1 and the last page (SubscriberDirectoryTests). The
    // view shows the page the directory gives, not the page asked for.
    [Fact]
    public async Task Index_PageBeyondTheEnd_ShowsThePageTheDirectoryGives()
    {
        _directory.SearchAsync("smith", 9, 20, Arg.Any<CancellationToken>())
            .Returns(new SubscriberSearchPage([], 30, Page: 2));
        var controller = Build();

        var result = await controller.Index("smith", "9", CancellationToken.None);

        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSearchViewModel>(
            Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.Page);
    }

    [Fact]
    public async Task Index_InvalidTerm_ShowsTheErrorSummary()
    {
        var controller = Build();

        var result = await controller.Index("a", null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSearchViewModel>(view.Model);
        Assert.NotNull(model.Query.Error);
    }

    // ── Person ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Person_UnknownId_Is404()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<SubscriberPersonPaging>(), Arg.Any<CancellationToken>())
            .Returns((SubscriberPerson?)null);
        var controller = Build();

        var result = await controller.Person(SubscriberId, 1, 1, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // The mailing lists and the followed pages each ask for their own page, by the CMS:PageLength setting.
    [Fact]
    public async Task Person_AsksForEachTablesOwnPage_ByThePageLengthSetting()
    {
        var controller = Build();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);
        _directory.GetPersonAsync(SubscriberId, Arg.Any<SubscriberPersonPaging>(), Arg.Any<CancellationToken>())
            .Returns(Person());

        await controller.Person(SubscriberId, 3, 2, CancellationToken.None);

        await _directory.Received(1).GetPersonAsync(
            SubscriberId, new SubscriberPersonPaging(3, 2, 7), Arg.Any<CancellationToken>());
    }

    // Each pager's links keep the other table's page, so paging one table does not reset the other.
    [Fact]
    public void PersonPageLinks_KeepTheOtherTablesPage()
    {
        var model = new DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberPersonViewModel
        {
            Id = SubscriberId,
            Person = Person() with
            {
                Lists = new AdminListPage<SubscriberListRow>([], 50, 2, 20),
                Pages = new AdminListPage<SubscriberPageRow>([], 70, 4, 20)
            }
        };

        Assert.Equal($"/admin/notifications/subscribers/{SubscriberId}?listsPage=3&pagesPage=4", model.ListsPageUrl(3));
        Assert.Equal($"/admin/notifications/subscribers/{SubscriberId}?listsPage=2&pagesPage=1", model.PagesPageUrl(1));
    }

    [Fact]
    public async Task Person_SetsCanErase_FromTheActionGrant()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<SubscriberPersonPaging>(), Arg.Any<CancellationToken>())
            .Returns(Person());
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.SubscriberErase).Returns(true);
        var controller = Build();

        var result = await controller.Person(SubscriberId, 1, 1, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberPersonViewModel>(view.Model);
        Assert.True(model.CanErase);
    }

    // ── Turn off / on ───────────────────────────────────────────────────────

    [Fact]
    public async Task TurnOff_Post_CallsSuppressWithTheCurrentUser_SetsTheBanner_AndRedirectsToThePerson()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person());
        var controller = Build();

        var result = await controller.TurnOff(SubscriberId, "person@example.test", CancellationToken.None);

        await _suppressions.Received(1).SuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SubscriberAdminController.Person), redirect.ActionName);
    }

    [Fact]
    public async Task TurnOn_Get_BounceReason_ShowsTheWarning()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(Person() with { SuppressionReason = "permanent-failure" });
        var controller = Build();

        var result = await controller.ConfirmTurnOn(SubscriberId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.Equal("permanent-failure", model.SuppressionReason);
    }

    [Fact]
    public async Task TurnOn_Get_ManualReason_HasNoBounceWarning()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(Person() with { SuppressionReason = "manual" });
        var controller = Build();

        var result = await controller.ConfirmTurnOn(SubscriberId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.Equal("manual", model.SuppressionReason);
    }

    [Fact]
    public async Task TurnOn_Post_WhenLifted_SetsTheBanner_AndRedirectsToThePerson()
    {
        _suppressions.UnsuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.Lifted, "person@example.test"));
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person());
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, "person@example.test", CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SubscriberAdminController.Person), redirect.ActionName);
        Assert.Equal(
            "Emails to this address have been turned back on",
            controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task TurnOn_Post_WhenNothingWasLifted_SetsNoBanner_ButStillRedirects()
    {
        // A partly-suppressed address routed to the person's non-suppressed row would otherwise
        // report success while doing nothing — the caller must be able to tell the two apart.
        _suppressions.UnsuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.NothingToLift, "person@example.test"));
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person());
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, "person@example.test", CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SubscriberAdminController.Person), redirect.ActionName);
        Assert.Null(controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task TurnOn_Post_WhenNothingWasLifted_AndThePersonIsGone_Is404()
    {
        _suppressions.UnsuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.NothingToLift, null));
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(Person(), (SubscriberPerson?)null);
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, "person@example.test", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task TurnOn_Post_RefusedBlocked_ReRendersTheWarning_SetsNoBanner_AndLeavesTheAddressSuppressed()
    {
        _suppressions.UnsuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.RefusedBlocked, "person@example.test"));
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(Person() with { SuppressionReason = "manual" });
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("TurnOn", view.ViewName);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.True(model.Blocked);
        Assert.Null(controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task TurnOn_Get_BlockedAddress_SetsTheWarningFlag()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person() with
        {
            Accounts = [new SubscriberAccountRow(
                Guid.NewGuid(), false, true, null, DateTime.UtcNow, null, null, null, null, null, null, null)]
        });
        var controller = Build();

        var result = await controller.ConfirmTurnOn(SubscriberId, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.True(model.Blocked);
    }

    // ── Erase ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Erase_Post_WithoutAChoice_ReRendersWithAnError()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0));
        var controller = Build();

        var result = await controller.Erase(SubscriberId, null, true, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberEraseViewModel>(view.Model);
        Assert.NotNull(model.ChoiceError);
        await _erasure.DidNotReceiveWithAnyArgs().EraseAsync(default, default, default, default);
    }

    [Fact]
    public async Task Erase_Post_WithoutTheCheckbox_ReRendersWithAnError()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0));
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", false, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberEraseViewModel>(view.Model);
        Assert.NotNull(model.ConfirmError);
        await _erasure.DidNotReceiveWithAnyArgs().EraseAsync(default, default, default, default);
    }

    [Fact]
    public async Task Erase_Post_CallsEraseWithTheChoice_AndTheCurrentUser()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0));
        _erasure.EraseAsync(SubscriberId, true, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(ErasureResult.Erased);
        var controller = Build();

        await controller.Erase(SubscriberId, "keep", true, "person@example.test", CancellationToken.None);

        await _erasure.Received(1).EraseAsync(SubscriberId, true, "admin-sub", "person@example.test", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Erase_Post_Success_RedirectsToSearch_WithABannerThatNamesNobody()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0));
        _erasure.EraseAsync(SubscriberId, false, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(ErasureResult.Erased);
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", true, "person@example.test", CancellationToken.None);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/notifications/subscribers", redirect.Url);
        var banner = controller.TempData["SubscriberAdminResult"] as string;
        Assert.DoesNotContain("person@example.test", banner ?? string.Empty);
    }

    [Fact]
    public async Task Erase_Post_UnknownId_Is404()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns((ErasurePreview?)null);
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", true, "person@example.test", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ── The address the operator saw ────────────────────────────────────────

    private const string ChangedAddress = "someone-else@example.test";

    [Fact]
    public async Task Erase_Post_WhenThePostedAddressIsNotTheCurrentOne_ErasesNothing_AndShowsTheCurrentAddress()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview(ChangedAddress, 2, 0, 0, 0));
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", true, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberEraseViewModel>(view.Model);
        Assert.Equal(ChangedAddress, model.Email);
        Assert.NotNull(model.ChangedNotice);
        await _erasure.DidNotReceiveWithAnyArgs().EraseAsync(default, default, default, default);
    }

    [Fact]
    public async Task Erase_Post_WithNoPostedAddress_ErasesNothing()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0));
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", true, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.NotNull(Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberEraseViewModel>(view.Model).ChangedNotice);
        await _erasure.DidNotReceiveWithAnyArgs().EraseAsync(default, default, default, default);
    }

    [Fact]
    public async Task Erase_Post_WhenTheServiceFindsTheAddressChangedAtTheLock_ReShowsThePage()
    {
        _erasure.PreviewAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(new ErasurePreview("person@example.test", 1, 0, 0, 0), new ErasurePreview(ChangedAddress, 2, 0, 0, 0));
        _erasure.EraseAsync(SubscriberId, false, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(ErasureResult.AddressChanged);
        var controller = Build();

        var result = await controller.Erase(SubscriberId, "forget", true, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberEraseViewModel>(view.Model);
        Assert.Equal(ChangedAddress, model.Email);
        Assert.NotNull(model.ChangedNotice);
        Assert.Null(controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task TurnOff_Post_WhenThePostedAddressIsNotTheCurrentOne_WritesNothing_AndReShowsThePage()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person(ChangedAddress));
        var controller = Build();

        var result = await controller.TurnOff(SubscriberId, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("TurnOff", view.ViewName);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.Equal(ChangedAddress, model.Email);
        Assert.NotNull(model.ChangedNotice);
        await _suppressions.DidNotReceiveWithAnyArgs().SuppressAsync(default, default, default, default);
    }

    [Fact]
    public async Task TurnOff_Post_WhenTheServiceFindsTheAddressChangedAtTheLock_ReShowsThePage()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>())
            .Returns(Person(), Person(ChangedAddress));
        _suppressions.SuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(SuppressOutcome.AddressChanged);
        var controller = Build();

        var result = await controller.TurnOff(SubscriberId, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.Equal(ChangedAddress, model.Email);
        Assert.NotNull(model.ChangedNotice);
        Assert.Null(controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task TurnOn_Post_WhenThePostedAddressIsNotTheCurrentOne_WritesNothing_AndReShowsThePage()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person(ChangedAddress));
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("TurnOn", view.ViewName);
        var model = Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model);
        Assert.Equal(ChangedAddress, model.Email);
        Assert.NotNull(model.ChangedNotice);
        await _suppressions.DidNotReceiveWithAnyArgs().UnsuppressAsync(default, default, default, default);
    }

    [Fact]
    public async Task TurnOn_Post_WhenTheServiceFindsTheAddressChangedAtTheLock_ReShowsThePage()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(Person());
        _suppressions.UnsuppressAsync(SubscriberId, "admin-sub", "person@example.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.AddressChanged, ChangedAddress));
        var controller = Build();

        var result = await controller.TurnOn(SubscriberId, "person@example.test", CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.NotNull(Assert.IsType<DfE.CheckPerformanceData.Web.Models.Notifications.SubscriberSuppressionActionViewModel>(view.Model).ChangedNotice);
        Assert.Null(controller.TempData["SubscriberAdminResult"]);
    }

    // ── Removing a subscription ─────────────────────────────────────────────

    private static readonly Guid ListId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PageId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OtherRowId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static SubscriberPerson PersonWithTwoRows() => Person() with
    {
        Accounts =
        [
            new SubscriberAccountRow(SubscriberId, true, false, null, DateTime.UtcNow, null, null, null, null, null, null, null),
            new SubscriberAccountRow(OtherRowId, false, false, null, DateTime.UtcNow, null, null, null, null, null, null, null)
        ]
    };

    [Fact]
    public void RemovalActions_ArePostsThatValidateTheAntiforgeryToken()
    {
        foreach (var name in new[] { nameof(SubscriberAdminController.RemoveFromList), nameof(SubscriberAdminController.StopFollowing) })
        {
            var method = typeof(SubscriberAdminController).GetMethod(name)!;
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    [Fact]
    public async Task RemoveFromList_RemovesEveryRowOfTheAddress_AndShowsABanner()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(PersonWithTwoRows());
        _memberships.RemoveAsync(ListId, Arg.Any<IReadOnlyCollection<Guid>>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(1);
        var controller = Build();

        var result = await controller.RemoveFromList(SubscriberId, ListId, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(SubscriberAdminController.Person), redirect.ActionName);
        await _memberships.Received(1).RemoveAsync(
            ListId, Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2 && ids.Contains(SubscriberId) && ids.Contains(OtherRowId)),
            "admin-sub", Arg.Any<CancellationToken>());
        Assert.Equal("Removed from the mailing list", controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task RemoveFromList_UnknownPerson_IsNotFound()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns((SubscriberPerson?)null);

        var result = await Build().RemoveFromList(SubscriberId, ListId, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        await _memberships.DidNotReceiveWithAnyArgs().RemoveAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task StopFollowing_UnsubscribesEveryRowOfTheAddress_AndShowsABanner()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(PersonWithTwoRows());
        _followers.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), "admin-sub", Arg.Any<CancellationToken>())
            .Returns(1);
        var controller = Build();

        var result = await controller.StopFollowing(SubscriberId, PageId, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        await _followers.Received(1).UnsubscribeAsync(
            PageId, Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2), "admin-sub", Arg.Any<CancellationToken>());
        Assert.Equal("Stopped following the page", controller.TempData["SubscriberAdminResult"]);
    }

    [Fact]
    public async Task StopFollowing_NothingToRemove_SaysSo()
    {
        _directory.GetPersonAsync(SubscriberId, Arg.Any<CancellationToken>()).Returns(PersonWithTwoRows());
        _followers.UnsubscribeAsync(PageId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(0);
        var controller = Build();

        await controller.StopFollowing(SubscriberId, PageId, CancellationToken.None);

        Assert.Equal("This person was not following that page", controller.TempData["SubscriberAdminResult"]);
    }
}
