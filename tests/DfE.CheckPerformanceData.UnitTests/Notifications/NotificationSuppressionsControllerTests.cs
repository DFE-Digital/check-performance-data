using System.Reflection;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationSuppressionsControllerTests
{
    private readonly ISuppressionService _suppressions = Substitute.For<ISuppressionService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();

    private NotificationSuppressionsController Sut()
    {
        _currentUser.UserId.Returns("admin-sub");
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        var controller = new NotificationSuppressionsController(_suppressions, _currentUser, _access, _settings);
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static SuppressedSubscriber Row(
        Guid? id = null, string email = "head@school.test", string reason = "permanent-failure",
        bool signedIn = true) => new(
            id ?? Guid.NewGuid(), email, reason, DateTime.UtcNow, signedIn, null);

    [Fact]
    public void Controller_IsGatedOnTheMailingListsSection()
    {
        var gate = typeof(NotificationSuppressionsController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.MailingLists, gate!.SectionKey);
    }

    [Theory]
    [InlineData(nameof(NotificationSuppressionsController.ConfirmLift))]
    [InlineData(nameof(NotificationSuppressionsController.Lift))]
    public void Lifting_IsAlsoGatedOnTheSubscribersSection(string action)
    {
        // Lifting turns email to an address back on, which is what the Subscribers key controls.
        var gate = typeof(NotificationSuppressionsController).GetMethod(action)!
            .GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.Subscribers, gate!.SectionKey);
    }

    private static AdminListPage<SuppressedSubscriber> PageOf(int total, params SuppressedSubscriber[] rows) =>
        new(rows, total, 1, 20);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Index_OffersTheLiftLink_OnlyToAUserWithTheSubscribersSection(bool granted)
    {
        _suppressions.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(PageOf(1, Row()));
        _access.CanAccessAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>(), AdminNavKeys.Subscribers)
            .Returns(granted);

        var result = await Sut().Index(0, CancellationToken.None);

        var model = Assert.IsType<SuppressionsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(granted, model.CanLift);
    }

    [Fact]
    public async Task Index_ReturnsTheSuppressedPage()
    {
        var row = Row(email: "bounced@school.test", reason: SuppressionReasons.PermanentFailure);
        // Deliberately different: two rows can share one address, so the page-count (rows, for
        // pagination) and the address-count (shown to the admin, matching the dashboard tile) must
        // come from different reads and must not be assumed equal.
        _suppressions.CountAsync(Arg.Any<CancellationToken>()).Returns(1);
        _suppressions.CountManualAsync(Arg.Any<CancellationToken>()).Returns(0);
        _suppressions.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(PageOf(2, row));

        var result = await Sut().Index(0, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<SuppressionsIndexViewModel>(view.Model);
        Assert.Equal(2, model.Total);
        Assert.Equal(1, model.AddressCount);
        var only = Assert.Single(model.Rows.Items);
        Assert.Equal("bounced@school.test", only.Email);
        Assert.Equal("Email address does not exist (permanent failure)", only.ReasonText);
    }

    [Fact]
    public async Task Index_PassesTheManuallyTurnedOffCount_SeparatelyFromTheAddressCount()
    {
        _suppressions.CountAsync(Arg.Any<CancellationToken>()).Returns(5);
        _suppressions.CountManualAsync(Arg.Any<CancellationToken>()).Returns(3);
        _suppressions.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(PageOf(5));

        var result = await Sut().Index(0, CancellationToken.None);

        var model = Assert.IsType<SuppressionsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.ManualCount);
    }

    // The service pages and clamps (SuppressionListPagingTests). The controller passes the page
    // asked for and the CMS:PageLength setting, not a fixed size.
    [Theory]
    [InlineData(4)]
    [InlineData(75)]
    public async Task Index_PageSize_ComesFromTheCmsPageLengthSetting(int configured)
    {
        var controller = Sut();
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(configured);
        _suppressions.ListAsync(2, configured, Arg.Any<CancellationToken>())
            .Returns(new AdminListPage<SuppressedSubscriber>([Row()], 300, 2, configured));

        var model = Assert.IsType<SuppressionsIndexViewModel>(
            Assert.IsType<ViewResult>(await controller.Index(2, CancellationToken.None)).Model);

        Assert.Equal(2, model.Rows.Page);
        Assert.Equal(300, model.Total);
        await _suppressions.Received(1).ListAsync(2, configured, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmLift_ForANonSuppressedSubscriber_Returns404()
    {
        var id = Guid.NewGuid();
        _suppressions.GetAsync(id, Arg.Any<CancellationToken>()).Returns((SuppressedSubscriber?)null);

        var result = await Sut().ConfirmLift(id, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task ConfirmLift_ForASuppressedSubscriber_ShowsTheDetail()
    {
        var id = Guid.NewGuid();
        var row = Row(id, reason: SuppressionReasons.RepeatedTemporaryFailure);
        _suppressions.GetAsync(id, Arg.Any<CancellationToken>()).Returns(row);

        var result = await Sut().ConfirmLift(id, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<ConfirmLiftViewModel>(view.Model);
        Assert.Equal("Three failed deliveries in a row", model.ReasonText);
    }

    [Fact]
    public async Task Lift_Post_CallsUnsuppressWithTheCurrentUser_SetsTheBanner_AndRedirects()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, "admin-sub", Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.Lifted, "lifted@school.test"));

        var controller = Sut();
        var result = await controller.Lift(id, null, CancellationToken.None);

        await _suppressions.Received(1).UnsuppressAsync(id, "admin-sub", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationSuppressionsController.Index), redirect.ActionName);
        var banner = (string)controller.TempData["SuppressionsResult"]!;
        Assert.Contains("l•••@s•••.test", banner);
        Assert.DoesNotContain("lifted@school.test", banner);
    }

    [Fact]
    public async Task Lift_Post_PassesTheAddressTheAdminWasShown()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, "admin-sub", "shown@school.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.Lifted, "shown@school.test"));

        await Sut().Lift(id, "shown@school.test", CancellationToken.None);

        await _suppressions.Received(1).UnsuppressAsync(id, "admin-sub", "shown@school.test", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Lift_Post_WhenTheAddressChanged_GoesBackToTheConfirmationWithANotice()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, "admin-sub", "old@school.test", Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.AddressChanged, null));
        var controller = Sut();

        var result = await controller.Lift(id, "old@school.test", CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationSuppressionsController.ConfirmLift), redirect.ActionName);
        Assert.Equal(id, redirect.RouteValues!["subscriberId"]);
        Assert.Contains("changed", (string)controller.TempData["SuppressionsNotice"]!);
        Assert.Null(controller.TempData["SuppressionsResult"]);
    }

    [Fact]
    public async Task Lift_Post_WhenNothingToLift_Returns404()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, Arg.Any<string?>(), null, Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.NothingToLift, null));

        var result = await Sut().Lift(id, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Lift_Post_WhenBlocked_SetsARefusalBanner_AndDoesNot404()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, "admin-sub", Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.RefusedBlocked, "blocked@school.test"));

        var controller = Sut();
        var result = await controller.Lift(id, null, CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationSuppressionsController.Index), redirect.ActionName);
        var banner = (string)controller.TempData["SuppressionsResult"]!;
        Assert.Contains("never to be contacted", banner);
        Assert.Contains("b•••@s•••.test", banner);
        Assert.DoesNotContain("blocked@school.test", banner);
    }

    [Fact]
    public void Lift_Post_RequiresAntiforgery()
    {
        var method = typeof(NotificationSuppressionsController).GetMethod(
            nameof(NotificationSuppressionsController.Lift));
        Assert.NotNull(method);
        Assert.NotNull(method!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // ── Reason text ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SuppressionReasons.PermanentFailure, "Email address does not exist (permanent failure)")]
    [InlineData(SuppressionReasons.RepeatedTemporaryFailure, "Three failed deliveries in a row")]
    [InlineData(SuppressionReasons.Manual, "Turned off by an administrator")]
    public void SuppressionReasonText_MapsEveryKnownReason(string reason, string expected)
    {
        Assert.Equal(expected, SuppressionReasonText.For(reason));
    }

    [Fact]
    public async Task ConfirmLift_SetsNoStoreOnTheResponse()
    {
        var id = Guid.NewGuid();
        _suppressions.GetAsync(id, Arg.Any<CancellationToken>()).Returns(Row(id));
        var sut = Sut();

        await sut.ConfirmLift(id, CancellationToken.None);

        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }
}
