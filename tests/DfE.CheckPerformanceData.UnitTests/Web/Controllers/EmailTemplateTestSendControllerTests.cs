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
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class EmailTemplateTestSendControllerTests
{
    private readonly ITemplateTestSendService _testSends = Substitute.For<ITemplateTestSendService>();
    private readonly IAdminAccessPolicy _adminAccess = Substitute.For<IAdminAccessPolicy>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly INotifyIdentity _identity = Substitute.For<INotifyIdentity>();
    private readonly Guid _templateId = Guid.NewGuid();

    public EmailTemplateTestSendControllerTests()
    {
        _currentUser.UserId.Returns("admin-1");
        _currentUser.DisplayName.Returns("Jane Admin");
        _currentUser.Email.Returns("jane.admin@education.gov.uk");
        _identity.IsFake.Returns(true);
        _testSends.GetContextAsync(_templateId, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendContext(
                _templateId, "test-key", "Test template", 2, false, "Draft PageTitle", [], TypedAddressAvailable: true));
        _adminAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplateTestSend).Returns(true);
    }

    private EmailTemplateTestSendController Sut()
    {
        var controller = new EmailTemplateTestSendController(_testSends, _adminAccess, _currentUser, _identity);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin-1")], "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    // ── Gating ──────────────────────────────────────────────────────────────

    [Fact]
    public void Controller_IsGatedByNotificationTemplates()
    {
        var gate = typeof(EmailTemplateTestSendController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationTemplates, gate!.SectionKey);
    }

    [Fact]
    public void SendToAddress_IsAlsoGatedByTestSendKey()
    {
        var method = typeof(EmailTemplateTestSendController).GetMethod(nameof(EmailTemplateTestSendController.SendToAddress));
        var gate = method!.GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationTemplateTestSend, gate!.SectionKey);
    }

    [Fact]
    public void SendToMe_HasNoActionLevelSectionGate()
    {
        var method = typeof(EmailTemplateTestSendController).GetMethod(nameof(EmailTemplateTestSendController.SendToMe));
        Assert.Null(method!.GetCustomAttribute<RequireAdminSectionAttribute>());
    }

    [Fact]
    public void BothPosts_ValidateAntiForgery()
    {
        var postMethods = typeof(EmailTemplateTestSendController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.NotEmpty(postMethods);
        Assert.All(postMethods, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    [Fact]
    public async Task ExportGate_TypedAddressWithoutTheKey_Gets404_WhileSendToMeStillWorks()
    {
        var fakeAccess = Substitute.For<IAdminAccessPolicy>();
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplates).Returns(true);
        fakeAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplateTestSend).Returns(false);

        var services = new ServiceCollection();
        services.AddSingleton(fakeAccess);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "someone")], "TestAuth"));
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        var classGate = typeof(EmailTemplateTestSendController).GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var classContext = new AuthorizationFilterContext(actionContext, []);
        await classGate.OnAuthorizationAsync(classContext);
        Assert.Null(classContext.Result);

        var addressGate = typeof(EmailTemplateTestSendController)
            .GetMethod(nameof(EmailTemplateTestSendController.SendToAddress))!.GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var addressContext = new AuthorizationFilterContext(actionContext, []);
        await addressGate.OnAuthorizationAsync(addressContext);
        Assert.IsType<NotFoundResult>(addressContext.Result);
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_UnknownVersion_Returns404()
    {
        _testSends.GetContextAsync(_templateId, 99, Arg.Any<CancellationToken>())
            .Returns((TemplateTestSendContext?)null);

        var result = await Sut().Index(_templateId, 99, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Index_SetsCanSendToAddress_FromPolicy()
    {
        _adminAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplateTestSend).Returns(false);

        var result = await Sut().Index(_templateId, 2, CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanSendToAddress);
    }

    [Fact]
    public async Task Index_SetsTypedAddressAvailable_FromTheContext()
    {
        _testSends.GetContextAsync(_templateId, 2, Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendContext(
                _templateId, "test-key", "Test template", 2, false, "Draft PageTitle", [], TypedAddressAvailable: false));

        var result = await Sut().Index(_templateId, 2, CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.TypedAddressAvailable);
    }

    [Fact]
    public async Task Index_InFakeMode_SetsIsFakeNotify()
    {
        _identity.IsFake.Returns(true);

        var result = await Sut().Index(_templateId, 2, CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.IsFakeNotify);
    }

    // ── Send to me ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SendToMe_Sent_RedirectsWithSuccessBanner_ThatDoesNotSayDelivered()
    {
        _testSends.SendToSelfAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.Sent, MaskedRecipient = "j•••@e•••.uk" });

        var sut = Sut();
        var result = await sut.SendToMe(_templateId, 2, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        var banner = (string)sut.TempData["TestSendBannerBody"]!;
        Assert.DoesNotContain("delivered", banner, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("received", banner, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendToMe_Logged_RedirectsWithLoggedNotSentBanner()
    {
        _testSends.SendToSelfAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.Logged, MaskedRecipient = "j•••@e•••.uk" });

        var sut = Sut();
        var result = await sut.SendToMe(_templateId, 2, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Test email logged, not sent", sut.TempData["TestSendBannerHeading"]);
        Assert.False((bool)sut.TempData["TestSendBannerIsSuccess"]!);
    }

    [Fact]
    public async Task SendToMe_RateLimited_ReRendersWithTheLimitMessage()
    {
        _testSends.SendToSelfAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult
            {
                Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.UserHour, LimitValue = 20,
                ResetsAtUtc = DateTime.UtcNow.AddMinutes(45)
            });

        var result = await Sut().SendToMe(_templateId, 2, CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.NotNull(model.SelfError);
        Assert.Contains("20 test emails", model.SelfError);
    }

    [Fact]
    public async Task SendToMe_UnknownVersion_Returns404()
    {
        _testSends.SendToSelfAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.NoSuchVersion });

        var result = await Sut().SendToMe(_templateId, 2, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ── Send to address ─────────────────────────────────────────────────────

    [Fact]
    public async Task SendToAddress_Invalid_ReRendersWithFieldError_AndKeepsTheAddress()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "not-an-address", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.InvalidAddress });

        var result = await Sut().SendToAddress(_templateId, 2, "not-an-address", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("not-an-address", model.Address);
        Assert.Contains("name@example.com", model.AddressError);
    }

    [Fact]
    public async Task SendToAddress_Blank_ReRendersWithEnterAnEmailAddress()
    {
        var result = await Sut().SendToAddress(_templateId, 2, "   ", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter an email address", model.AddressError);
        await _testSends.DidNotReceiveWithAnyArgs().SendToAddressAsync(default, default, default!, default, default);
    }

    [Fact]
    public async Task SendToAddress_RateLimited_ReRendersWithLimitAndResetTime()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "uat-target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult
            {
                Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.Address, LimitValue = 5,
                ResetsAtUtc = DateTime.UtcNow.AddHours(20)
            });

        var result = await Sut().SendToAddress(_templateId, 2, "uat-target@example.com", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("5 test emails", model.AddressError);
        Assert.Equal("uat-target@example.com", model.Address);
    }

    [Fact]
    public async Task SendToAddress_HashingUnavailable_Message()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.HashingUnavailable });

        var result = await Sut().SendToAddress(_templateId, 2, "target@example.com", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("not available in this environment", model.AddressError);
    }

    [Fact]
    public async Task SendToAddress_NotOnGuestList_Message()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.NotOnGuestList });

        var result = await Sut().SendToAddress(_templateId, 2, "target@example.com", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("trial mode", model.AddressError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendToAddress_SendFailed_Message()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.SendFailed });

        var result = await Sut().SendToAddress(_templateId, 2, "target@example.com", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("try again later", model.AddressError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendToAddress_Sent_TempDataNeverHoldsTheTypedAddress()
    {
        _testSends.SendToAddressAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "someone@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult { Status = TemplateTestSendStatus.Sent, MaskedRecipient = "s•••@e•••.com" });

        var sut = Sut();
        await sut.SendToAddress(_templateId, 2, "someone@example.com", CancellationToken.None);

        foreach (var value in sut.TempData.Values)
        {
            Assert.DoesNotContain("someone@example.com", value?.ToString() ?? string.Empty);
        }
    }
}
