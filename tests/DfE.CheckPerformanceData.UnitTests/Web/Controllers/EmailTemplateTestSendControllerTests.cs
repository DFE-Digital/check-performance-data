using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Common;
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
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly Guid _templateId = Guid.NewGuid();

    public EmailTemplateTestSendControllerTests()
    {
        _currentUser.UserId.Returns("admin-1");
        _currentUser.DisplayName.Returns("Jane Admin");
        _currentUser.Email.Returns("jane.admin@education.gov.uk");
        SetNotifyIsLive(false);
        _testSends.GetContextAsync(_templateId, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendContext(
                _templateId, "test-key", "Test template", 2, false, "Draft PageTitle", []));
        _adminAccess.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.NotificationTemplateTestSend).Returns(true);
    }

    private void SetNotifyIsLive(bool isLive) =>
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: isLive ? NotifyMode.Live : NotifyMode.NoKey,
            KeySource: isLive ? ValueSource.Configuration : ValueSource.None,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true,
            ServiceLabel: isLive ? "Live" : NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [],
            DirectSends: isLive ? DirectSendBehaviour.Send : DirectSendBehaviour.Mock,
            Outbox: isLive ? OutboxBehaviour.Send : OutboxBehaviour.Simulate));

    private EmailTemplateTestSendController Sut()
    {
        var controller = new EmailTemplateTestSendController(
            _testSends, _adminAccess, _currentUser, _runtime,
            Microsoft.Extensions.Options.Options.Create(new NotificationAbuseSettings { TestSendMaxRecipients = 7 }));
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin-1")], "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    // A send answers with a 303 redirect, so a refresh or a second submit cannot send again. The
    // page that follows shows the result from TempData.
    private async Task<TemplateTestSendViewModel> PostThenGetAsync(string addresses)
    {
        var sut = Sut();
        var post = await sut.SendToAddresses(_templateId, 2, addresses, CancellationToken.None);
        var redirect = Assert.IsType<SeeOtherRedirectResult>(post);
        Assert.Equal($"/admin/notifications/templates/{_templateId}/versions/2/test", redirect.Url);
        return Assert.IsType<TemplateTestSendViewModel>(
            Assert.IsType<ViewResult>(await sut.Index(_templateId, 2, CancellationToken.None)).Model);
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
    public void SendToAddresses_IsAlsoGatedByTestSendKey()
    {
        var method = typeof(EmailTemplateTestSendController).GetMethod(nameof(EmailTemplateTestSendController.SendToAddresses));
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
            .GetMethod(nameof(EmailTemplateTestSendController.SendToAddresses))!.GetCustomAttribute<RequireAdminSectionAttribute>()!;
        var addressContext = new AuthorizationFilterContext(actionContext, []);
        await addressGate.OnAuthorizationAsync(addressContext);
        Assert.IsType<NotFoundResult>(addressContext.Result);
    }

    // ── Index ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_ShowsTheConfiguredMaximumNumberOfRecipients()
    {
        var model = Assert.IsType<TemplateTestSendViewModel>(
            Assert.IsType<ViewResult>(await Sut().Index(_templateId, 2, CancellationToken.None)).Model);

        Assert.Equal(7, model.MaxRecipients);
    }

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
    public async Task Index_InFakeMode_SetsIsFakeNotify()
    {
        SetNotifyIsLive(false);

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

        Assert.Equal($"/admin/notifications/templates/{_templateId}/versions/2/test", Assert.IsType<SeeOtherRedirectResult>(result).Url);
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

        Assert.Equal($"/admin/notifications/templates/{_templateId}/versions/2/test", Assert.IsType<SeeOtherRedirectResult>(result).Url);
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

    // ── Send to addresses ────────────────────────────────────────────────────

    [Fact]
    public async Task SendToAddresses_InvalidList_ReRendersWithFieldError_AndKeepsTheTypedList()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "not-an-address", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = "Enter email addresses in the correct format, like name@example.com. Check: not-an-address"
            });

        var result = await Sut().SendToAddresses(_templateId, 2, "not-an-address", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("not-an-address", model.Addresses);
        Assert.Contains("name@example.com", model.AddressesError);
    }

    [Fact]
    public async Task SendToAddresses_Blank_ReRendersWithEnterAtLeastOneAddress()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "   ", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = "Enter at least one email address"
            });

        var result = await Sut().SendToAddresses(_templateId, 2, "   ", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter at least one email address", model.AddressesError);
    }

    [Fact]
    public async Task SendToAddresses_UnknownVersion_Returns404()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult { Status = TemplateTestSendStatus.NoSuchVersion });

        var result = await Sut().SendToAddresses(_templateId, 2, "a@example.com", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task SendToAddresses_LinkRejected_ReRendersWithFieldError()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.LinkRejected,
                AddressListError = "This email's links do not point at this service, so a test cannot be sent."
            });

        var result = await Sut().SendToAddresses(_templateId, 2, "a@example.com", CancellationToken.None);

        var model = Assert.IsType<TemplateTestSendViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("links do not point at this service", model.AddressesError);
    }

    [Fact]
    public async Task SendToAddresses_AllSent_ResultsTableAndSuccessBanner()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com,b@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results =
                [
                    new TemplateTestRecipientResult("a•••@e•••.com", TemplateTestSendStatus.Sent, null, null, null),
                    new TemplateTestRecipientResult("b•••@e•••.com", TemplateTestSendStatus.Sent, null, null, null)
                ]
            });

        var model = await PostThenGetAsync("a@example.com,b@example.com");
        Assert.Equal("Test email sent", model.AddressesBannerHeading);
        Assert.Equal("Sent to 2 addresses.", model.AddressesBannerBody);
        Assert.True(model.AddressesBannerIsSuccess);
        Assert.Equal(2, model.AddressesResults.Count);
        Assert.All(model.AddressesResults, r => Assert.Equal("Sent", r.Result));
    }

    [Fact]
    public async Task SendToAddresses_RateLimitedRow_ShowsTheLimitSentence()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("a•••@e•••.com", TemplateTestSendStatus.RateLimited, TemplateTestLimit.Address, 5, null)]
            });

        var model = await PostThenGetAsync("a@example.com");
        Assert.Equal("Not sent: this address has had 5 test emails in 24 hours", model.AddressesResults[0].Result);
        Assert.Equal("Test email sent to 0 of 1 addresses", model.AddressesBannerHeading);
    }

    [Fact]
    public async Task SendToAddresses_NotOnGuestList_ResultRow()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("t•••@e•••.com", TemplateTestSendStatus.NotOnGuestList, null, null, null)]
            });

        var model = await PostThenGetAsync("target@example.com");
        Assert.Equal("Not sent: this address is not on the team or guest list", model.AddressesResults[0].Result);
    }

    [Fact]
    public async Task SendToAddresses_Suppressed_ResultRowSaysTheAddressIsBlocked()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("t•••@e•••.com", TemplateTestSendStatus.Suppressed, null, null, null)]
            });

        var model = await PostThenGetAsync("target@example.com");
        Assert.Equal(
            "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it",
            model.AddressesResults[0].Result);
    }

    [Fact]
    public async Task SendToAddresses_Logged_MockedBannerNamesTheReason()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "target@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("t•••@e•••.com", TemplateTestSendStatus.Logged, null, null, NotifyMockReason.SendingOff)]
            });

        var model = await PostThenGetAsync("target@example.com");
        Assert.Equal("Test email logged, not sent", model.AddressesBannerHeading);
        Assert.Equal(
            "Email sending is turned off. The email was written to the application log instead.",
            model.AddressesBannerBody);
        Assert.Equal("Logged, not sent", model.AddressesResults[0].Result);
    }

    [Fact]
    public async Task SendToAddresses_Sent_TempDataNeverHoldsTheTypedAddress()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "someone@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("s•••@e•••.com", TemplateTestSendStatus.Sent, null, null, null)]
            });

        var sut = Sut();
        await sut.SendToAddresses(_templateId, 2, "someone@example.com", CancellationToken.None);

        foreach (var value in sut.TempData.Values)
        {
            Assert.DoesNotContain("someone@example.com", value?.ToString() ?? string.Empty);
        }
    }

    [Fact]
    public async Task SendToMe_ReRender_SetsNoStoreOnTheResponse()
    {
        _testSends.SendToSelfAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendResult
            {
                Status = TemplateTestSendStatus.RateLimited, Limit = TemplateTestLimit.UserHour, LimitValue = 20,
                ResetsAtUtc = DateTime.UtcNow.AddMinutes(45)
            });
        var sut = Sut();

        var result = await sut.SendToMe(_templateId, 2, CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task SendToAddresses_ReRender_SetsNoStoreOnTheResponse()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "not-an-address", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = "Enter email addresses in the correct format"
            });
        var sut = Sut();

        var result = await sut.SendToAddresses(_templateId, 2, "not-an-address", CancellationToken.None);

        Assert.IsType<ViewResult>(result);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task SendToAddresses_ResultShowsOnce_ARefreshOfThePageShowsNoResults()
    {
        _testSends.SendToAddressesAsync(_templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com", Arg.Any<CancellationToken>())
            .Returns(new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.Sent,
                Results = [new TemplateTestRecipientResult("a•••@e•••.com", TemplateTestSendStatus.Sent, null, null, null)]
            });
        var sut = Sut();
        await sut.SendToAddresses(_templateId, 2, "a@example.com", CancellationToken.None);

        var first = Assert.IsType<TemplateTestSendViewModel>(
            Assert.IsType<ViewResult>(await sut.Index(_templateId, 2, CancellationToken.None)).Model);
        var second = Assert.IsType<TemplateTestSendViewModel>(
            Assert.IsType<ViewResult>(await sut.Index(_templateId, 2, CancellationToken.None)).Model);

        Assert.Single(first.AddressesResults);
        Assert.Empty(second.AddressesResults);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        await _testSends.Received(1).SendToAddressesAsync(
            _templateId, 2, Arg.Any<TemplateTestSender>(), "a@example.com", Arg.Any<CancellationToken>());
    }
}
