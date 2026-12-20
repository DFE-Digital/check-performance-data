using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Application.Admin;
using System.Reflection;
using System.Security.Claims;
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

public sealed class EmailLogControllerTests
{
    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly IEmailLogResender _resender = Substitute.For<IEmailLogResender>();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly ISubscriberDirectory _subscribers = Substitute.For<ISubscriberDirectory>();
    private readonly IAdminAccessPolicy _access = Substitute.For<IAdminAccessPolicy>();

    public EmailLogControllerTests()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(20);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
        _log.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<EmailLogOutcome?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogPage([], 0));
    }

    private EmailLogController Build(string identityName = "admin@education.gov.uk")
    {
        var controller = new EmailLogController(_log, _resender, _settings, _subscribers, _access);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, identityName)], "test"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    private static EmailLogEntryView Entry(EmailLogOutcome outcome = EmailLogOutcome.NotSent, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        CreatedAtUtc = DateTime.UtcNow,
        Source = EmailLogSource.Module,
        TemplateKey = "Generic",
        Recipient = "someone@school.test",
        Subject = "Confirm your email",
        Personalisation = new Dictionary<string, string?> { ["subject"] = "Confirm your email", ["body"] = "Hello" },
        Outcome = outcome,
        OutcomeDetail = outcome == EmailLogOutcome.Sent ? null : "Sending is switched off."
    };

    // ── Gates ──────────────────────────────────────────────────────────────

    [Fact]
    public void Controller_IsGatedByTheEmailLogSection()
    {
        var gate = typeof(EmailLogController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.EmailLog, gate!.SectionKey);
    }

    [Theory]
    [InlineData(nameof(EmailLogController.Resend))]
    [InlineData(nameof(EmailLogController.ConfirmDelete))]
    [InlineData(nameof(EmailLogController.Delete))]
    public void ResendAndDelete_NeedTheManageSectionAsWellAsTheReadOne(string action)
    {
        var gate = typeof(EmailLogController).GetMethod(action)!.GetCustomAttribute<RequireAdminSectionAttribute>();

        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.EmailLogManage, gate!.SectionKey);
    }

    [Theory]
    [InlineData(nameof(EmailLogController.Index))]
    [InlineData(nameof(EmailLogController.Detail))]
    public void ReadingTheLog_NeedsOnlyTheReadSection(string action)
    {
        Assert.Null(typeof(EmailLogController).GetMethod(action)!.GetCustomAttribute<RequireAdminSectionAttribute>());
    }

    [Theory]
    [InlineData(nameof(EmailLogController.Resend))]
    [InlineData(nameof(EmailLogController.ConfirmDelete))]
    [InlineData(nameof(EmailLogController.Delete))]
    public async Task AReaderWithoutTheManageSection_GetsA404_AndTheRefusalIsLogged(string action)
    {
        var policy = Substitute.For<IAdminAccessPolicy>();
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLog).Returns(true);
        policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLogManage).Returns(false);
        var logger = new DfE.CheckPerformanceData.Application.UnitTests.Common.RecordingLogger<RequireAdminSectionAttribute>();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(policy)
            .AddSingleton<Microsoft.Extensions.Logging.ILogger<RequireAdminSectionAttribute>>(logger)
            .BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], "test")),
            RequestServices = services
        };
        var context = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(
            new ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(),
                new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()), []);

        var gate = typeof(EmailLogController).GetMethod(action)!.GetCustomAttribute<RequireAdminSectionAttribute>()!;
        await gate.OnAuthorizationAsync(context);

        Assert.IsType<NotFoundResult>(context.Result);
        var entry = Assert.Single(logger.Entries);
        Assert.Contains(AdminNavKeys.EmailLogManage, entry.Message);
    }

    [Fact]
    public async Task Index_PassesTheManageGrantToTheView()
    {
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLogManage).Returns(false);
        var denied = Assert.IsType<EmailLogIndexViewModel>(
            Assert.IsType<ViewResult>(await Build().Index(null, null, null, default)).Model);
        Assert.False(denied.CanManage);

        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLogManage).Returns(true);
        var granted = Assert.IsType<EmailLogIndexViewModel>(
            Assert.IsType<ViewResult>(await Build().Index(null, null, null, default)).Model);
        Assert.True(granted.CanManage);
    }

    [Fact]
    public async Task Detail_PassesTheManageGrantToTheView()
    {
        var entry = Entry();
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLogManage).Returns(false);
        var denied = Assert.IsType<EmailLogDetailViewModel>(
            Assert.IsType<ViewResult>(await Build().Detail(entry.Id, null, null, null, default)).Model);
        Assert.False(denied.CanManage);

        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.EmailLogManage).Returns(true);
        var granted = Assert.IsType<EmailLogDetailViewModel>(
            Assert.IsType<ViewResult>(await Build().Detail(entry.Id, null, null, null, default)).Model);
        Assert.True(granted.CanManage);
    }

    [Fact]
    public void EveryPost_RequiresAntiforgery()
    {
        var posts = typeof(EmailLogController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.Equal(2, posts.Count);
        Assert.All(posts, m => Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
    }

    // ── List ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_LooksUpSubscriberIdsForTheRecipients_WhenTheViewerMaySeeSubscribers()
    {
        var entry = Entry();
        var subscriberId = Guid.NewGuid();
        _log.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<EmailLogOutcome?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogPage([entry], 1));
        _subscribers.FindIdsByAddressesAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, Guid> { [entry.Recipient] = subscriberId });

        var result = await Build().Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.True(model.CanOpenSubscribers);
        Assert.True(model.CanOpenSends);
        Assert.Equal(subscriberId, model.SubscriberIds[entry.Recipient]);
    }

    [Fact]
    public async Task Index_WithoutTheSubscribersGrant_DoesNotLookUpOrLink()
    {
        _access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), AdminNavKeys.Subscribers).Returns(false);
        _log.ListAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<EmailLogOutcome?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogPage([Entry()], 1));

        var result = await Build().Index(null, null, null, CancellationToken.None);

        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.False(model.CanOpenSubscribers);
        Assert.Empty(model.SubscriberIds);
        await _subscribers.DidNotReceive().FindIdsByAddressesAsync(
            Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Detail_CarriesTheSubscriberIdAndTheGrants()
    {
        var entry = Entry();
        var subscriberId = Guid.NewGuid();
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        _subscribers.FindIdsByAddressesAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, Guid> { [entry.Recipient] = subscriberId });

        var result = await Build().Detail(entry.Id, null, null, null, CancellationToken.None);

        var model = Assert.IsType<EmailLogDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(subscriberId, model.SubscriberId);
        Assert.True(model.CanOpenSubscribers);
        Assert.True(model.CanOpenSends);
    }

    [Fact]
    public async Task Index_PageSizeComesFromTheCmsPageLengthSetting()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(7);

        var result = await Build().Index(null, null, null, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.IsType<EmailLogIndexViewModel>(view.Model);
        await _log.Received(1).ListAsync(1, 7, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_NonPositivePageLength_FallsBackToTwenty()
    {
        _settings.GetIntAsync(SettingKeys.CmsPageLength).Returns(0);

        await Build().Index(null, null, null, CancellationToken.None);

        await _log.Received(1).ListAsync(1, 20, null, null, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("not-sent", EmailLogOutcome.NotSent)]
    [InlineData("failed", EmailLogOutcome.Failed)]
    [InlineData("sent", EmailLogOutcome.Sent)]
    public async Task Index_StatusFilter_IsPassedThrough(string status, EmailLogOutcome expected)
    {
        _log.ListAsync(2, 20, expected, null, Arg.Any<CancellationToken>()).Returns(new EmailLogPage([Entry()], 40));

        var result = await Build().Index(status, null, "2", CancellationToken.None);

        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(status, model.Status);
        Assert.Equal(2, model.CurrentPage);
        Assert.Equal(2, model.TotalPages);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    public async Task Index_UnknownOrMissingStatus_ListsEveryRow(string? status)
    {
        var result = await Build().Index(status, null, "not-a-number", CancellationToken.None);

        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("", model.Status);
        await _log.Received(1).ListAsync(1, 20, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Index_PagePastTheEnd_ShowsTheLastPage()
    {
        _log.ListAsync(9, 20, null, null, Arg.Any<CancellationToken>()).Returns(new EmailLogPage([], 30));
        _log.ListAsync(2, 20, null, null, Arg.Any<CancellationToken>()).Returns(new EmailLogPage([Entry()], 30));

        var result = await Build().Index(null, null, "9", CancellationToken.None);

        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(2, model.CurrentPage);
        Assert.Single(model.Page.Entries);
    }

    [Fact]
    public async Task Index_SearchText_IsTrimmedAndPassedToTheLog()
    {
        var result = await Build().Index(null, "  jo@school.test ", null, CancellationToken.None);

        await _log.Received(1).ListAsync(1, 20, null, "jo@school.test", Arg.Any<CancellationToken>());
        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("jo@school.test", model.Search);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Index_BlankSearch_IsNoSearch(string? q)
    {
        var result = await Build().Index(null, q, null, CancellationToken.None);

        await _log.Received(1).ListAsync(1, 20, null, null, Arg.Any<CancellationToken>());
        var model = Assert.IsType<EmailLogIndexViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("", model.Search);
    }

    [Fact]
    public async Task Detail_RemembersTheSearch_AndFindsTheOriginalOfAResend()
    {
        var original = Entry(EmailLogOutcome.Sent);
        var resend = Entry() with { ResendOfId = original.Id };
        _log.GetAsync(resend.Id, Arg.Any<CancellationToken>()).Returns(resend);
        _log.GetAsync(original.Id, Arg.Any<CancellationToken>()).Returns(original);

        var result = await Build().Detail(resend.Id, "failed", "a b", "3", CancellationToken.None);

        var model = Assert.IsType<EmailLogDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Same(original, model.Original);
        Assert.False(model.OriginalDeleted);
        Assert.Equal("/admin/notifications/email-log?status=failed&q=a%20b&page=3", model.ListUrl);
    }

    [Fact]
    public async Task Detail_OfAResendWhoseOriginalIsGone_SaysSo()
    {
        var resend = Entry() with { ResendOfId = Guid.NewGuid() };
        _log.GetAsync(resend.Id, Arg.Any<CancellationToken>()).Returns(resend);
        _log.GetAsync(resend.ResendOfId!.Value, Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);

        var result = await Build().Detail(resend.Id, null, null, null, CancellationToken.None);

        var model = Assert.IsType<EmailLogDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(model.Original);
        Assert.True(model.OriginalDeleted);
    }

    [Fact]
    public async Task Resend_CarriesTheSearchIntoTheRedirect()
    {
        _resender.ResendAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogResendResult(EmailLogResendStatus.Sent, null, "n"));

        var result = await Build().Resend(Guid.NewGuid(), "sent", "jo@school.test", "2", CancellationToken.None);

        Assert.Equal("/admin/notifications/email-log?status=sent&q=jo%40school.test&page=2",
            Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    [Fact]
    public async Task Delete_CarriesTheSearchIntoTheRedirect()
    {
        _log.DeleteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        var result = await Build().Delete(Guid.NewGuid(), null, "needle", null, CancellationToken.None);

        Assert.Equal("/admin/notifications/email-log?q=needle", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── Detail ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Detail_UnknownEntry_Returns404()
    {
        _log.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);

        var result = await Build().Detail(Guid.NewGuid(), null, null, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Detail_ShowsTheEntry_AndRemembersWhereTheListWas()
    {
        var entry = Entry();
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);

        var result = await Build().Detail(entry.Id, "failed", null, "3", CancellationToken.None);

        var model = Assert.IsType<EmailLogDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Same(entry, model.Entry);
        Assert.Equal("/admin/notifications/email-log?status=failed&page=3", model.ListUrl);
    }

    // ── Resend ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Resend_ResendsAsTheCurrentUser_AndGoesBackToTheSameListPage()
    {
        var id = Guid.NewGuid();
        _resender.ResendAsync(id, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogResendResult(EmailLogResendStatus.Sent, null, "notify-1"));

        // The audit actor is the sign-in subject (NameIdentifier), as in every other admin
        // action, never the display name.
        var controller = Build("lead@education.gov.uk");
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "lead@education.gov.uk"), new Claim(ClaimTypes.NameIdentifier, "subject-lead")], "test"));
        var result = await controller.Resend(id, "not-sent", null, "2", CancellationToken.None);

        await _resender.Received(1).ResendAsync(id, "subject-lead", Arg.Any<CancellationToken>());
        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/admin/notifications/email-log?status=not-sent&page=2", redirect.Url);
        Assert.Equal("success", controller.TempData["EmailLogResultKind"]);
        Assert.Contains("sent", (string)controller.TempData["EmailLogResult"]!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(EmailLogResendStatus.NotSent, "The email was not sent")]
    [InlineData(EmailLogResendStatus.Failed, "The email could not be sent")]
    [InlineData(EmailLogResendStatus.NotResendable, "This email cannot be resent")]
    public async Task Resend_ThatDidNotSend_SaysSoWithTheReason(EmailLogResendStatus status, string expectedStart)
    {
        var id = Guid.NewGuid();
        _resender.ResendAsync(id, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogResendResult(status, "GOV.UK Notify is not set up to send emails."));

        var controller = Build();
        var result = await controller.Resend(id, null, null, null, CancellationToken.None);

        var redirect = Assert.IsType<SeeOtherRedirectResult>(result);
        Assert.Equal("/admin/notifications/email-log", redirect.Url);
        Assert.Equal("important", controller.TempData["EmailLogResultKind"]);
        var message = (string)controller.TempData["EmailLogResult"]!;
        Assert.StartsWith(expectedStart, message);
        Assert.Contains("GOV.UK Notify is not set up to send emails.", message);
    }

    [Fact]
    public async Task Resend_UnknownEntry_Returns404()
    {
        _resender.ResendAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogResendResult(EmailLogResendStatus.NotFound, "There is no such email in the log."));

        var result = await Build().Resend(Guid.NewGuid(), null, null, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Resend_AStatusThatIsNotAFilter_IsNotCarriedIntoTheRedirect()
    {
        _resender.ResendAsync(Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new EmailLogResendResult(EmailLogResendStatus.Sent, null, "n"));

        var result = await Build().Resend(Guid.NewGuid(), "//evil.example", null, "-4", CancellationToken.None);

        Assert.Equal("/admin/notifications/email-log", Assert.IsType<SeeOtherRedirectResult>(result).Url);
    }

    // ── Delete ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmDelete_UnknownEntry_Returns404()
    {
        _log.GetAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);

        var result = await Build().ConfirmDelete(Guid.NewGuid(), null, null, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task ConfirmDelete_ShowsTheEntry()
    {
        var entry = Entry();
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);

        var result = await Build().ConfirmDelete(entry.Id, "sent", null, null, CancellationToken.None);

        var model = Assert.IsType<EmailLogDetailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Same(entry, model.Entry);
        Assert.Equal("/admin/notifications/email-log?status=sent", model.ListUrl);
    }

    [Fact]
    public async Task Delete_DeletesTheEntry_AndGoesBackToTheListWithABanner()
    {
        var id = Guid.NewGuid();
        _log.DeleteAsync(id, Arg.Any<CancellationToken>()).Returns(true);

        var controller = Build();
        var result = await controller.Delete(id, "failed", null, null, CancellationToken.None);

        await _log.Received(1).DeleteAsync(id, Arg.Any<CancellationToken>());
        Assert.Equal("/admin/notifications/email-log?status=failed", Assert.IsType<SeeOtherRedirectResult>(result).Url);
        Assert.Equal("Email log entry deleted", controller.TempData["EmailLogResult"]);
        Assert.Equal("success", controller.TempData["EmailLogResultKind"]);
    }

    [Fact]
    public async Task Delete_UnknownEntry_Returns404()
    {
        _log.DeleteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        var result = await Build().Delete(Guid.NewGuid(), null, null, null, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }
}
