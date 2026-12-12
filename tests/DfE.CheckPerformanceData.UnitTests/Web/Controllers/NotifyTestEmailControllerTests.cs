using System.Reflection;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class NotifyTestEmailControllerTests
{
    private readonly ITestEmailService _testEmail = Substitute.For<ITestEmailService>();
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();
    private readonly IRecipientHasher _hasher = Substitute.For<IRecipientHasher>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly NotificationAbuseSettings _abuse = new() { TestSendMaxRecipients = 10 };

    public NotifyTestEmailControllerTests()
    {
        _currentUser.UserId.Returns("admin-1");
        _currentUser.DisplayName.Returns("Jane Admin");
        _currentUser.Email.Returns("jane.admin@education.gov.uk");

        // Rate limiter always allows: refusal behaviour is TestSendBatchRunnerTests' job, not this
        // controller's — here we're pinning validation, aggregation and banner/result-row wording.
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult($"hash-{ci.Arg<string>()}"));
    }

    private NotifyTestEmailController Sut()
    {
        var rateLimits = new TestSendRateLimits(_rateLimiter, _abuse, new NotificationHostEnvironment("test-env", false));
        var batchRunner = new TestSendBatchRunner(rateLimits, _hasher);
        var controller = new NotifyTestEmailController(
            _testEmail, batchRunner, _currentUser, Options.Create(_abuse), NullLogger<NotifyTestEmailController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        return controller;
    }

    private void StubSend(TestEmailStatus status, NotifyMockReason? mockReason = null) =>
        _testEmail.SendAsync(Arg.Any<TestEmailRequest>(), Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(new TestEmailSendResult
            {
                Status = status,
                MaskedRecipient = RecipientMask.Mask(ci.Arg<TestEmailRequest>().To),
                MockReason = mockReason
            }));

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
    public async Task Post_BlankTo_EnterAtLeastOneAddress()
    {
        var result = await Sut().Index(to: "", subject: "Subject", body: "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter at least one email address", model.ToError);
        await _testEmail.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default);
    }

    [Fact]
    public async Task Post_TooManyAddresses_Error()
    {
        var to = string.Join(",", Enumerable.Range(1, 11).Select(i => $"a{i}@example.com"));

        var result = await Sut().Index(to, "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter no more than 10 email addresses", model.ToError);
    }

    [Fact]
    public async Task Post_InvalidAddress_ErrorNamesTheBadEntries()
    {
        var result = await Sut().Index("good@example.com, not-an-address", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("not-an-address", model.ToError);
        await _testEmail.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default);
    }

    [Fact]
    public async Task Post_BlankSubject_Error()
    {
        var result = await Sut().Index("a@example.com", "", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter a subject", model.SubjectError);
    }

    [Fact]
    public async Task Post_TooLongSubject_Error()
    {
        var result = await Sut().Index("a@example.com", new string('a', 201), "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Subject must be 200 characters or fewer", model.SubjectError);
    }

    [Fact]
    public async Task Post_BlankBody_Error()
    {
        var result = await Sut().Index("a@example.com", "Subject", "", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Enter a body", model.BodyError);
    }

    [Fact]
    public async Task Post_TooLongBody_Error()
    {
        var result = await Sut().Index("a@example.com", "Subject", new string('a', 5001), CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Body must be 5,000 characters or fewer", model.BodyError);
    }

    // ── Sending ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Post_AllSent_BannerSaysSentToNAddresses()
    {
        StubSend(TestEmailStatus.Sent);

        var result = await Sut().Index("a@example.com,b@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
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

        var result = await Sut().Index("a@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Sent to 1 address.", model.BannerBody);
    }

    [Fact]
    public async Task Post_AllMocked_BannerNamesTheReason()
    {
        StubSend(TestEmailStatus.Logged, NotifyMockReason.SendingOff);

        var result = await Sut().Index("a@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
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
        var callCount = 0;
        _testEmail.SendAsync(Arg.Any<TestEmailRequest>(), Arg.Any<TemplateTestSender>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                callCount++;
                var status = callCount == 1 ? TestEmailStatus.Sent : TestEmailStatus.SendFailed;
                return Task.FromResult(new TestEmailSendResult
                {
                    Status = status, MaskedRecipient = RecipientMask.Mask(ci.Arg<TestEmailRequest>().To)
                });
            });

        var result = await Sut().Index("a@example.com,b@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Test email sent to 1 of 2 addresses", model.BannerHeading);
        Assert.False(model.BannerIsSuccess);
        Assert.Equal("Sent", model.Results[0].Result);
        Assert.Equal("Not sent: GOV.UK Notify rejected it", model.Results[1].Result);
    }

    [Fact]
    public async Task Post_NotOnGuestList_ResultRowSaysSo()
    {
        StubSend(TestEmailStatus.NotOnGuestList);

        var result = await Sut().Index("a@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Not sent: this address is not on the team or guest list", model.Results[0].Result);
    }

    [Fact]
    public async Task Post_SuppressedAddress_ResultRowSaysItIsBlocked()
    {
        StubSend(TestEmailStatus.Suppressed);

        var result = await Sut().Index("a@example.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(
            "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it",
            model.Results[0].Result);
    }

    [Fact]
    public async Task Post_ResultsNeverContainTheRawAddress()
    {
        StubSend(TestEmailStatus.Sent);

        var result = await Sut().Index("jane.smith@gmail.com", "Subject", "Body", CancellationToken.None);

        var model = Assert.IsType<NotifyTestEmailViewModel>(Assert.IsType<ViewResult>(result).Model);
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
}
