using System.Reflection;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using DfE.CheckPerformanceData.Web.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class NotifyTestEmailControllerTests
{
    private readonly ITestEmailService _testEmail = Substitute.For<ITestEmailService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly NotificationAbuseSettings _abuse = new() { TestSendMaxRecipients = 10 };

    public NotifyTestEmailControllerTests()
    {
        _currentUser.UserId.Returns("admin-1");
        _currentUser.DisplayName.Returns("Jane Admin");
        _currentUser.Email.Returns("jane.admin@education.gov.uk");
    }

    private NotifyTestEmailController Sut()
    {
        var httpContext = new DefaultHttpContext();
        return new NotifyTestEmailController(
            _testEmail, _currentUser, Options.Create(_abuse), NullLogger<NotifyTestEmailController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>())
        };
    }

    // A send answers with a 303 redirect, so a refresh or a second submit cannot send again. The
    // page that follows shows the result from TempData.
    private async Task<NotifyTestEmailViewModel> PostThenGetAsync(string to)
    {
        var sut = Sut();
        var post = await sut.Index(to, "Subject", "Body", CancellationToken.None);
        var redirect = Assert.IsType<SeeOtherRedirectResult>(post);
        Assert.Equal("/admin/notifications/settings/test-email", redirect.Url);
        return Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(sut.Index()).Model);
    }

    // Validation and the rate limits are the service's job (TestEmailServiceBatchTests); the
    // controller only turns the service's answer into a page, so the service is stubbed here.
    private void StubSend(TestEmailStatus status, NotifyMockReason? mockReason = null) =>
        StubOutcomes(addresses => addresses.Select(a => Attempted(a, status, mockReason)).ToList());

    private void StubOutcomes(
        Func<IReadOnlyList<string>, IReadOnlyList<TestSendBatchOutcome<TestEmailSendResult>>> build) =>
        _testEmail.SendToAddressesAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(new TestEmailBatchResult
            {
                Outcomes = build(RecipientList.Parse(ci.ArgAt<string?>(0), 10).Addresses)
            }));

    private void StubInvalid(string? toError = null, string? subjectError = null, string? bodyError = null) =>
        _testEmail.SendToAddressesAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(new TestEmailBatchResult { ToError = toError, SubjectError = subjectError, BodyError = bodyError });

    private static TestSendBatchOutcome<TestEmailSendResult> Attempted(
        string address, TestEmailStatus status, NotifyMockReason? mockReason = null) =>
        new(address, new TestEmailSendResult
        {
            Status = status, MaskedRecipient = RecipientMask.Mask(address), MockReason = mockReason
        }, null);

    // ── Gates ───────────────────────────────────────────────────────────────

    [Fact]
    public void ClassGate_IsNotificationSettings()
    {
        var gate = typeof(NotifyTestEmailController).GetCustomAttribute<RequireAdminSectionAttribute>();
        Assert.NotNull(gate);
        Assert.Equal(AdminNavKeys.NotificationSettings, gate!.SectionKey);
    }

    [Fact]
    public void IndexActions_AreAlsoGatedOnNotificationTestEmail()
    {
        foreach (var method in typeof(NotifyTestEmailController).GetMethods(
                     BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var gate = method.GetCustomAttribute<RequireAdminSectionAttribute>();
            Assert.NotNull(gate);
            Assert.Equal(AdminNavKeys.NotificationTestEmail, gate!.SectionKey);
        }
    }

    [Fact]
    public void Post_ValidatesAntiforgery()
    {
        var post = typeof(NotifyTestEmailController).GetMethods()
            .Single(m => m.Name == nameof(NotifyTestEmailController.Index) && m.GetCustomAttribute<HttpPostAttribute>() is not null);

        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    // ── Validation ────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_ServiceRefusesTheForm_ShowsItsErrorsAndTheTypedValues()
    {
        StubInvalid("to-error", "subject-error", "body-error");

        var result = await Sut().Index("typed-to", "typed-subject", "typed-body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("to-error", model.ToError);
        Assert.Equal("subject-error", model.SubjectError);
        Assert.Equal("body-error", model.BodyError);
        Assert.Equal("typed-to", model.To);
        Assert.Equal("typed-subject", model.Subject);
        Assert.Equal("typed-body", model.Body);
        Assert.Empty(model.Results);
        Assert.Null(model.BannerHeading);
    }

    [Fact]
    public async Task Post_PassesTheTypedValuesAndTheSignedInSenderToTheService()
    {
        StubSend(TestEmailStatus.Sent);

        await Sut().Index("a@example.com", "Subject", "Body", CancellationToken.None);

        await _testEmail.Received(1).SendToAddressesAsync(
            "a@example.com", "Subject", "Body",
            Arg.Is<TemplateTestSender>(t => t.UserId == "admin-1" && t.DisplayName == "Jane Admin"),
            Arg.Any<CancellationToken>());
    }

    // ── Sending ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_AllSent_BannerSaysSentToNAddresses()
    {
        StubSend(TestEmailStatus.Sent);

        var model = await PostThenGetAsync("a@example.com,b@example.com");
        Assert.Equal("Test email sent", model.BannerHeading);
        Assert.Equal("Sent to 2 addresses.", model.BannerBody);
        Assert.True(model.BannerIsSuccess);
        Assert.Equal(2, model.Results.Count);
        Assert.All(model.Results, r => Assert.Equal("Sent", r.Result));
    }

    [Fact]
    public async Task Post_AllSent_SingleAddress_UsesSingularWording()
    {
        StubSend(TestEmailStatus.Sent);

        var model = await PostThenGetAsync("a@example.com");
        Assert.Equal("Sent to 1 address.", model.BannerBody);
    }

    [Fact]
    public async Task Post_AllMocked_BannerNamesTheReason()
    {
        StubSend(TestEmailStatus.Logged, NotifyMockReason.SendingOff);

        var model = await PostThenGetAsync("a@example.com");
        Assert.Equal("Test email logged, not sent", model.BannerHeading);
        Assert.Equal(
            "Email sending is turned off. The email was written to the application log instead.",
            model.BannerBody);
        Assert.False(model.BannerIsSuccess);
        Assert.Equal("Logged, not sent", model.Results[0].Result);
    }

    [Fact]
    public async Task Post_Partial_BannerSaysSentOfTotal()
    {
        StubOutcomes(addresses =>
        [
            Attempted(addresses[0], TestEmailStatus.Sent),
            Attempted(addresses[1], TestEmailStatus.SendFailed)
        ]);

        var model = await PostThenGetAsync("a@example.com,b@example.com");
        Assert.Equal("Test email sent to 1 of 2 addresses", model.BannerHeading);
        Assert.False(model.BannerIsSuccess);
        Assert.Equal("Sent", model.Results[0].Result);
        Assert.Equal("Not sent: GOV.UK Notify rejected it", model.Results[1].Result);
    }

    [Fact]
    public async Task Post_NotOnGuestList_ResultRowSaysSo()
    {
        StubSend(TestEmailStatus.NotOnGuestList);

        var model = await PostThenGetAsync("a@example.com");
        Assert.Equal("Not sent: this address is not on the team or guest list", model.Results[0].Result);
    }

    [Fact]
    public async Task Post_SuppressedAddress_ResultRowSaysItIsBlocked()
    {
        StubSend(TestEmailStatus.Suppressed);

        var model = await PostThenGetAsync("a@example.com");
        Assert.Equal(
            "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it",
            model.Results[0].Result);
    }

    [Fact]
    public async Task Post_RateLimitedAddress_ResultRowGivesTheLimitSentence_AndTheBannerCountsOnlySent()
    {
        var refusal = new TestSendRateLimitRefusal(TemplateTestLimit.UserHour, 20, DateTime.UtcNow.AddHours(1));
        StubOutcomes(addresses =>
        [
            Attempted(addresses[0], TestEmailStatus.Sent),
            new TestSendBatchOutcome<TestEmailSendResult>(addresses[1], null, refusal)
        ]);

        var model = await PostThenGetAsync("a@example.com,b@example.com");
        Assert.Equal("Test email sent to 1 of 2 addresses", model.BannerHeading);
        Assert.Equal("Not sent: you have sent 20 test emails in the last hour", model.Results[1].Result);
        Assert.DoesNotContain("b@example.com", model.Results[1].MaskedAddress);
    }

    [Fact]
    public async Task Post_ResultsNeverContainTheRawAddress()
    {
        StubSend(TestEmailStatus.Sent);

        var model = await PostThenGetAsync("jane.smith@gmail.com");
        Assert.DoesNotContain("jane.smith", model.Results[0].MaskedAddress, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Get_ReturnsTheFormWithNoResults()
    {
        var result = Sut().Index();

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Empty(model.Results);
        Assert.Equal(10, model.MaxRecipients);
    }

    [Fact]
    public async Task Post_ResultShowsOnce_ARefreshOfThePageShowsNoResultsAndSendsNothing()
    {
        StubSend(TestEmailStatus.Sent);
        var sut = Sut();
        await sut.Index("a@example.com", "Subject", "Body", CancellationToken.None);

        var first = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(sut.Index()).Model);
        var second = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(sut.Index()).Model);

        Assert.Single(first.Results);
        Assert.Empty(second.Results);
        Assert.Null(second.BannerHeading);
        Assert.Contains("no-store", sut.Response.Headers.CacheControl.ToString());
        await _testEmail.Received(1).SendToAddressesAsync(
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>());
    }
}
