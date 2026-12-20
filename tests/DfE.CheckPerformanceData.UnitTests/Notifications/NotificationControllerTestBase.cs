using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Extensions;
using DfE.CheckPerformanceData.Web.Common;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The substitutes and the arranged controllers that the tests of the visitor-facing notification
// controllers share. Each test gets a new instance, so a test never sees another test's stubs.
public abstract class NotificationControllerTestBase
{
    protected const string UserSub = "dsi-caller";

    protected readonly ISubscriptionService _subscriptions = Substitute.For<ISubscriptionService>();

    protected readonly ISubscriberTokenService _tokens = Substitute.For<ISubscriberTokenService>();

    protected readonly IOpenSignupService _openSignup = Substitute.For<IOpenSignupService>();

    protected readonly ISubscriptionReader _reader = Substitute.For<ISubscriptionReader>();

    protected readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();

    protected readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    protected readonly IOpenSignupSourceCheck _sourceCheck = Substitute.For<IOpenSignupSourceCheck>();

    protected readonly ITokenPreferencesService _tokenPreferences = Substitute.For<ITokenPreferencesService>();

    protected readonly IPageFollowWelcomeQueue _welcome = Substitute.For<IPageFollowWelcomeQueue>();

    protected readonly ListJoinIntents _joinIntents = new(new FakeTimeProvider(DateTimeOffset.UtcNow));

    protected readonly Microsoft.AspNetCore.DataProtection.IDataProtectionProvider _protection =
        new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();

    protected readonly ISession _session = new DfE.CheckPerformanceData.Application.UnitTests.Web.Session.ListJoinIntentsTests.FakeSession();

    protected readonly CapturingLogger _logger = new();

    protected readonly IDigestSendTimeTextProvider _sendTime = Substitute.For<IDigestSendTimeTextProvider>();

    // The page an Email sign-up widget sent the visitor from. The source check is a substitute that
    // refuses by default, so a test that wants the address form has to say so.
    protected static readonly Guid SourcePage = new("bbbbbbbb-0000-0000-0000-000000000002");

    protected void AllowOpenSignupFromTheSourcePage() =>
        _sourceCheck.AllowsOpenListSignupAsync(SourcePage, "ks4", Arg.Any<CancellationToken>()).Returns(true);

    // The source page has a published Email sign-up widget for the list, so a signed-in visitor may
    // join it from there. The substitute refuses every other page and list.
    protected void OfferTheListOnTheSourcePage(string listKey = "ks4") =>
        _sourceCheck.OffersListAsync(SourcePage, listKey, Arg.Any<CancellationToken>()).Returns(true);

    protected NotificationPreferencesController Preferences(
        bool signedIn = true, string? givenName = null, string? familyName = null) =>
        Arrange(new NotificationPreferencesController(_subscriptions, _currentUser, _sendTime), signedIn, givenName, familyName);

    protected NotificationPageFollowController PageFollow(
        bool signedIn = true, string? givenName = null, string? familyName = null) =>
        Arrange(
            new NotificationPageFollowController(
                _subscriptions, _openSignup, _pageNodes, _currentUser, _sourceCheck, _welcome, _joinIntents, _logger),
            signedIn, givenName, familyName);

    protected NotificationListSignupController ListSignup(
        bool signedIn = true, string? givenName = null, string? familyName = null) =>
        Arrange(
            new NotificationListSignupController(
                _subscriptions, _openSignup, _reader, _pageNodes, _currentUser, _sourceCheck, _joinIntents, _logger),
            signedIn, givenName, familyName);

    protected NotificationSignupConfirmationController Confirmation(
        bool signedIn = true, string? givenName = null, string? familyName = null) =>
        Arrange(new NotificationSignupConfirmationController(_openSignup, _protection), signedIn, givenName, familyName);

    protected NotificationLinksController Links(
        bool signedIn = true, string? givenName = null, string? familyName = null) =>
        Arrange(new NotificationLinksController(_tokens, _tokenPreferences, _sendTime), signedIn, givenName, familyName);


    private T Arrange<T>(T controller, bool signedIn, string? givenName, string? familyName) where T : Controller
    {
        _currentUser.Email.Returns("head@school.test");
        _currentUser.DisplayName.Returns("Head");
        _currentUser.OrganisationName.Returns("Test School");
        _currentUser.Ukprn.Returns("10001234");
        _welcome.TryEnqueue(default!).ReturnsForAnyArgs(true);
        _sourceCheck.IsPublishedPageAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        _sourceCheck.OffersPageFollowAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        var httpContext = new DefaultHttpContext { Session = _session };
        if (signedIn)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserSub) };
            if (givenName is not null) claims.Add(new Claim(ClaimTypes.GivenName, givenName));
            if (familyName is not null) claims.Add(new Claim(ClaimTypes.Surname, familyName));
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
        }

        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());

        // Url.IsLocalUrl is what stands between returnPath and an open redirect, so the helper has
        // to be the real one rather than a substitute that would wave everything through.
        controller.Url = new UrlHelper(new ActionContext(
            httpContext, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
        return controller;
    }

    protected void PublishTheSourcePageAt(string path) =>
        _pageNodes.GetNodeByIdAsync(SourcePage).Returns(new PageNodeDto
        {
            Id = SourcePage, Segment = "ks4", Path = path, Title = "KS4", PageType = "content"
        });

    protected void ActiveNamesList() =>
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true,
            NameCollection = NameCollection.Required
        });

    //
    // The address form is offered only when the page the visitor came from has a published Email
    // sign-up widget for this list with "Only people signed in" unticked. Otherwise the visitor is
    // told to sign in. IOpenSignupSourceCheck makes the decision; these tests pin the wiring.

    protected void ActiveList() =>
        _reader.GetListByKeyAsync("ks4", Arg.Any<CancellationToken>()).Returns(new MailingListDto
        {
            Id = Guid.NewGuid(), Key = "ks4", Name = "KS4 updates", IsActive = true
        });


    protected void AllowOpenPageFollow(bool askName = false) =>
        _sourceCheck.GetOpenPageFollowAsync(SourcePage, Arg.Any<CancellationToken>())
            .Returns(new OpenPageFollowSource(SourcePage, "KS4 guidance", askName));


    protected sealed class CapturingLogger : ILogger<NotificationPageFollowController>, ILogger<NotificationListSignupController>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }
}
