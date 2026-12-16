using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ContentBlocks;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class ContactControllerTests
{
    private readonly IContactFormDefinitionSource _definitions = Substitute.For<IContactFormDefinitionSource>();
    private readonly IContactSubmissionService _submissions = Substitute.For<IContactSubmissionService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IContentBlockService _contentBlocks = Substitute.For<IContentBlockService>();
    private readonly ILogger<ContactController> _logger = Substitute.For<ILogger<ContactController>>();

    // Not the live URL: proves the redirect takes the configured value, not a constant.
    private const string SurveyUrl = "https://survey.example/feedback";
    private readonly IOptions<FeedbackSurveySettings> _feedbackSurvey =
        Options.Create(new FeedbackSurveySettings { Url = SurveyUrl });

    public ContactControllerTests()
    {
        _definitions.Get().Returns(ContactFormTestDefinitions.Simple());
    }

    private ContactController CreateSut(bool authenticated, out DefaultHttpContext httpContext)
    {
        httpContext = new DefaultHttpContext();
        httpContext.Request.Host = new HostString("localhost");
        var identity = authenticated ? new ClaimsIdentity("TestAuth") : new ClaimsIdentity();
        httpContext.User = new ClaimsPrincipal(identity);
        return new ContactController(
            _definitions,
            _submissions,
            Options.Create(new ContactFormSettings()),
            _analytics,
            _currentUser,
            _contentBlocks,
            _feedbackSurvey,
            _logger)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>()),
        };
    }

    private static void PostForm(DefaultHttpContext context, Dictionary<string, StringValues> values, FormFileCollection? files = null) =>
        context.Request.Form = new FormCollection(values, files ?? new FormFileCollection());

    private static Dictionary<string, StringValues> ValidValues() => new()
    {
        ["email"] = "name@example.com",
        ["your-name"] = "Sam Example",
        ["query-type"] = "other_enquiry",
        ["query-detail"] = "Some detail",
        ["subject"] = "A subject",
        ["description"] = "A description",
    };

    [Fact]
    public async Task Index_signed_out_shows_an_empty_form()
    {
        var sut = CreateSut(authenticated: false, out var ctx);

        var vm = Model(await sut.Index(null));

        Assert.False(vm.IsSignedIn);
        Assert.Empty(vm.Values);
        Assert.Equal("no-store", ctx.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Index_signed_in_prefills_the_fields_from_DfE_Sign_in()
    {
        _currentUser.Email.Returns("user@school.example");
        _currentUser.DisplayName.Returns("Sam Example");
        var sut = CreateSut(authenticated: true, out _);

        var vm = Model(await sut.Index(null));

        Assert.True(vm.IsSignedIn);
        Assert.Equal("user@school.example", vm.Value("email"));
        Assert.Equal("Sam Example", vm.Value("your-name"));
    }

    [Fact]
    public async Task Index_captures_safe_returnUrl_and_rejects_unsafe_or_contact()
    {
        var sut = CreateSut(authenticated: false, out _);
        Assert.Equal("/guidance/ks4", Model(await sut.Index("/guidance/ks4")).ReturnUrl);
        Assert.Null(Model(await sut.Index("//evil.example")).ReturnUrl);
        Assert.Null(Model(await sut.Index("/contact?returnUrl=/x")).ReturnUrl);
    }

    [Fact]
    public async Task Submit_with_a_honeypot_value_creates_no_ticket_and_shows_the_sent_page()
    {
        var sut = CreateSut(authenticated: false, out var ctx);
        var values = ValidValues();
        values[ContactFormViewModel.HoneypotField] = "https://spam.example";
        PostForm(ctx, values);

        var result = await sut.Submit(CancellationToken.None);

        Assert.Equal("/contact/sent", Assert.IsType<RedirectResult>(result).Url);
        Assert.Null(sut.TempData["ContactTicketId"]);
        await _submissions.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default);
    }

    [Fact]
    public async Task Submit_invalid_reshows_the_form_with_errors_and_the_typed_values()
    {
        var sut = CreateSut(authenticated: false, out var ctx);
        var values = ValidValues();
        values.Remove("subject");
        PostForm(ctx, values);

        var result = await sut.Submit(CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("Index", view.ViewName);
        var vm = Assert.IsType<ContactFormViewModel>(view.Model);
        Assert.Equal("subject", Assert.Single(vm.Errors).FieldId);
        Assert.Equal("Sam Example", vm.Value("your-name"));
        Assert.False(sut.ModelState.IsValid);
        await _submissions.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default);
    }

    [Fact]
    public async Task Submit_with_a_file_of_the_wrong_type_shows_a_file_error()
    {
        var sut = CreateSut(authenticated: false, out var ctx);
        var bytes = "MZ not allowed"u8.ToArray();
        var files = new FormFileCollection
        {
            new FormFile(new MemoryStream(bytes), 0, bytes.Length, ContactFormViewModel.AttachmentsField, "run.exe"),
        };
        PostForm(ctx, ValidValues(), files);

        var result = await sut.Submit(CancellationToken.None);

        var vm = Assert.IsType<ContactFormViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(ContactFormViewModel.AttachmentsField, Assert.Single(vm.Errors).FieldId);
    }

    [Fact]
    public async Task Submit_valid_sends_the_ticket_and_shows_the_reference()
    {
        _submissions.SendAsync(default!, default!, default).ReturnsForAnyArgs(new ContactSendResult(12345));
        var sut = CreateSut(authenticated: false, out var ctx);
        PostForm(ctx, ValidValues());

        var result = await sut.Submit(CancellationToken.None);

        Assert.Equal("/contact/sent", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("12345", sut.TempData["ContactTicketId"]);
        await _submissions.Received(1).SendAsync(
            Arg.Is<ContactSubmission>(s => s.RequesterEmail == "name@example.com" && !s.IsSignedIn),
            Arg.Is<IReadOnlyList<ContactAttachment>>(a => a.Count == 0),
            Arg.Any<CancellationToken>());
        await _analytics.Received(1).TrackAsync(
            Arg.Is<ContactUsSubmittedEvent>(e => e.EnquiryType == "other_enquiry" && !e.IsAuthenticated),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Submit_valid_but_queued_shows_the_sent_page_with_no_reference()
    {
        _submissions.SendAsync(default!, default!, default).ReturnsForAnyArgs(new ContactSendResult(null));
        var sut = CreateSut(authenticated: false, out var ctx);
        PostForm(ctx, ValidValues());

        var result = await sut.Submit(CancellationToken.None);

        Assert.Equal("/contact/sent", Assert.IsType<RedirectResult>(result).Url);
        Assert.Null(sut.TempData["ContactTicketId"]);
    }

    [Fact]
    public void Sent_without_a_submission_goes_back_to_the_form()
    {
        var sut = CreateSut(authenticated: false, out _);

        Assert.Equal("/contact", Assert.IsType<RedirectResult>(sut.Sent()).Url);
    }

    [Fact]
    public void Sent_after_a_submission_shows_the_reference()
    {
        var sut = CreateSut(authenticated: false, out _);
        sut.TempData["ContactSent"] = true;
        sut.TempData["ContactTicketId"] = "12345";

        var view = Assert.IsType<ViewResult>(sut.Sent());

        Assert.Equal("12345", view.ViewData["ContactTicketId"]);
    }

    [Fact]
    public async Task FeedbackLink_tracks_referer_path_only_and_redirects_to_the_survey()
    {
        var sut = CreateSut(authenticated: false, out var ctx);
        ctx.Request.Headers.Referer = "https://localhost/CheckYourPupilData/x?includedSearch=Smith";

        var result = await sut.FeedbackLink();

        // Redirect, not LocalRedirect: the survey is an external Microsoft Forms page, and the
        // target comes from FeedbackSurveySettings rather than a constant.
        Assert.Equal(SurveyUrl, Assert.IsType<RedirectResult>(result).Url);
        await _analytics.Received(1).TrackAsync(
            Arg.Is<FeedbackClickedEvent>(e => e.PagePath == "/CheckYourPupilData/x"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FeedbackLink_sends_no_referrer_on_to_the_survey()
    {
        // A Referrer-Policy on a redirect response governs the redirected request, so the
        // survey host never sees which service page the user was on. The same-origin hop
        // that RefererPagePath reads is unaffected.
        var sut = CreateSut(authenticated: false, out var ctx);
        ctx.Request.Headers.Referer = "https://localhost/CheckYourPupilData/x";

        await sut.FeedbackLink();

        Assert.Equal("no-referrer", ctx.Response.Headers["Referrer-Policy"].ToString());
    }

    [Fact]
    public async Task FeedbackLink_cross_origin_referer_yields_null_page_path()
    {
        // AB#286387 whole-branch review Finding 2: only same-origin referers are trusted
        // as a page_path source.
        var sut = CreateSut(authenticated: false, out var ctx);
        ctx.Request.Headers.Referer = "https://evil.example/CheckYourPupilData/x";

        await sut.FeedbackLink();

        await _analytics.Received(1).TrackAsync(
            Arg.Is<FeedbackClickedEvent>(e => e.PagePath == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FeedbackLink_long_same_origin_referer_path_is_truncated()
    {
        var longPath = "/" + new string('a', 250);
        var expectedTruncated = longPath[..100];
        var sut = CreateSut(authenticated: false, out var ctx);
        ctx.Request.Headers.Referer = $"https://localhost{longPath}";

        await sut.FeedbackLink();

        await _analytics.Received(1).TrackAsync(
            Arg.Is<FeedbackClickedEvent>(e => e.PagePath == expectedTruncated),
            Arg.Any<CancellationToken>());
    }

    private static ContactFormViewModel Model(IActionResult result) =>
        Assert.IsType<ContactFormViewModel>(Assert.IsType<ViewResult>(result).Model);
}
