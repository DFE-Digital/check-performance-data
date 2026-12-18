using System.Reflection;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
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

    private NotificationSuppressionsController Sut()
    {
        _currentUser.UserId.Returns("admin-sub");
        var controller = new NotificationSuppressionsController(_suppressions, _currentUser, _access);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Index_OffersTheLiftLink_OnlyToAUserWithTheSubscribersSection(bool granted)
    {
        _suppressions.ListAsync(1, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([Row()]);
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
        _suppressions.CountRowsAsync(Arg.Any<CancellationToken>()).Returns(2);
        _suppressions.CountAsync(Arg.Any<CancellationToken>()).Returns(1);
        _suppressions.CountManualAsync(Arg.Any<CancellationToken>()).Returns(0);
        _suppressions.ListAsync(1, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([row]);

        var result = await Sut().Index(0, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<SuppressionsIndexViewModel>(view.Model);
        Assert.Equal(2, model.Total);
        Assert.Equal(1, model.AddressCount);
        var only = Assert.Single(model.Rows);
        Assert.Equal("bounced@school.test", only.Email);
        Assert.Equal("Email address does not exist (permanent failure)", only.ReasonText);
    }

    [Fact]
    public async Task Index_PassesTheManuallyTurnedOffCount_SeparatelyFromTheAddressCount()
    {
        _suppressions.CountRowsAsync(Arg.Any<CancellationToken>()).Returns(5);
        _suppressions.CountAsync(Arg.Any<CancellationToken>()).Returns(5);
        _suppressions.CountManualAsync(Arg.Any<CancellationToken>()).Returns(3);
        _suppressions.ListAsync(1, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);

        var result = await Sut().Index(0, CancellationToken.None);

        var model = Assert.IsType<SuppressionsIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(3, model.ManualCount);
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
        _suppressions.UnsuppressAsync(id, "admin-sub", null, Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.Lifted, "lifted@school.test"));

        var controller = Sut();
        var result = await controller.Lift(id, CancellationToken.None);

        await _suppressions.Received(1).UnsuppressAsync(id, "admin-sub", null, Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(NotificationSuppressionsController.Index), redirect.ActionName);
        var banner = (string)controller.TempData["SuppressionsResult"]!;
        Assert.Contains("l•••@s•••.test", banner);
        Assert.DoesNotContain("lifted@school.test", banner);
    }

    [Fact]
    public async Task Lift_Post_WhenNothingToLift_Returns404()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, Arg.Any<string?>(), null, Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.NothingToLift, null));

        var result = await Sut().Lift(id, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Lift_Post_WhenBlocked_SetsARefusalBanner_AndDoesNot404()
    {
        var id = Guid.NewGuid();
        _suppressions.UnsuppressAsync(id, "admin-sub", null, Arg.Any<CancellationToken>())
            .Returns(new UnsuppressResult(UnsuppressOutcome.RefusedBlocked, "blocked@school.test"));

        var controller = Sut();
        var result = await controller.Lift(id, CancellationToken.None);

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
