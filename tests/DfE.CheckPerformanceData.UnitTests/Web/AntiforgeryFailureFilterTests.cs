using System.Security.Claims;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Web.Filters;
using DfE.CheckPerformanceData.Web.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class AntiforgeryFailureFilterTests
{
    private const string CookieName = ".AspNetCore.Antiforgery.test";
    private const string FormField = "__RequestVerificationToken";
    private const string TokenValue = "secret-token-value";
    private const string JourneyPath = "/Journey/11111111-1111-1111-1111-111111111111/page/reason";

    private readonly RecordingLogger<AntiforgeryFailureFilter> _logger = new();

    [Fact]
    public async Task Failure_IsLoggedAsAWarning_WithPathMethodAndUserId()
    {
        var http = Post(userId: "dsi-user-1", cookie: true, token: true);

        await RunAsync(http, new AntiforgeryValidationFailedResult());

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(nameof(AntiforgeryFailureFilter.AntiforgeryValidationFailed), entry.EventId.Name);
        Assert.Contains("POST", entry.Message);
        Assert.Contains(JourneyPath, entry.Message);
        Assert.Contains("dsi-user-1", entry.Message);
    }

    // A notification link carries a live token in its path. The stored log message can be read and
    // exported by admins, so the path is masked the same way the request log masks it.
    [Theory]
    [InlineData("/notifications/preferences/Xk3vQ9mT7pLw2RzB8nYd4HsA6cFe1JgU/pages/22222222-2222-2222-2222-222222222222/stop",
        "Xk3vQ9mT7pLw2RzB8nYd4HsA6cFe1JgU")]
    [InlineData("/notifications/confirm/Qa1Zw2Sx3Ed4Rf5Tg6Hy7Uj8Ik9Ol0Pm", "Qa1Zw2Sx3Ed4Rf5Tg6Hy7Uj8Ik9Ol0Pm")]
    public async Task Failure_OnATokenPath_LogsTheMaskedPath_NotTheToken(string path, string rawToken)
    {
        var http = Post(userId: "dsi-user-1", cookie: true, token: true);
        http.Request.Path = path;

        await RunAsync(http, new AntiforgeryValidationFailedResult());

        var message = Assert.Single(_logger.Entries).Message;
        Assert.DoesNotContain(rawToken, message);
        Assert.Contains(DfE.CheckPerformanceData.Web.Analytics.QueryRedaction.RedactPath(path)!, message);
        Assert.Contains(DfE.CheckPerformanceData.Web.Analytics.QueryRedaction.Mask, message);
    }

    [Fact]
    public async Task Failure_LogsWhetherTheCookieAndTheRequestTokenArePresent_ButNotTheirValues()
    {
        var http = Post(userId: "dsi-user-1", cookie: false, token: true);

        await RunAsync(http, new AntiforgeryValidationFailedResult());

        var message = Assert.Single(_logger.Entries).Message;
        Assert.Contains("cookie present False", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("request token present True", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TokenValue, message);
    }

    [Fact]
    public async Task Failure_ShowsTheSessionChangedPage_WithStatus400()
    {
        var http = Post(userId: "dsi-user-1", cookie: true, token: true);
        http.Request.Headers.Referer = "https://cpd.example" + JourneyPath + "?x=1";

        var context = await RunAsync(http, new AntiforgeryValidationFailedResult());

        var view = Assert.IsType<ViewResult>(context.Result);
        Assert.Equal(AntiforgeryFailureFilter.ViewName, view.ViewName);
        Assert.Equal(StatusCodes.Status400BadRequest, view.StatusCode);
        var model = Assert.IsType<AntiforgeryFailureViewModel>(view.ViewData.Model);
        Assert.Equal(JourneyPath + "?x=1", model.ReturnUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://other.example/Journey/x/page/reason")]
    [InlineData("not a url")]
    public async Task Failure_WithNoSameSiteReferer_LinksToTheStartPage(string? referer)
    {
        var http = Post(userId: null, cookie: true, token: false);
        if (referer is not null) http.Request.Headers.Referer = referer;

        var context = await RunAsync(http, new AntiforgeryValidationFailedResult());

        var model = Assert.IsType<AntiforgeryFailureViewModel>(Assert.IsType<ViewResult>(context.Result).ViewData.Model);
        Assert.Equal("/", model.ReturnUrl);
    }

    [Theory]
    [InlineData(typeof(InvalidDataException))]
    [InlineData(typeof(IOException))]
    public async Task Failure_WhenTheFormCannotBeRead_StillShowsTheSessionChangedPage(Type exceptionType)
    {
        var http = Post(userId: "dsi-user-1", cookie: true, token: true);
        var formFeature = NSubstitute.Substitute.For<Microsoft.AspNetCore.Http.Features.IFormFeature>();
        formFeature.HasFormContentType.Returns(true);
        formFeature.ReadFormAsync(Arg.Any<CancellationToken>())
            .Returns<Task<IFormCollection>>(_ => throw (Exception)Activator.CreateInstance(exceptionType, "too large")!);
        http.Features.Set(formFeature);

        var context = await RunAsync(http, new AntiforgeryValidationFailedResult());

        Assert.IsType<ViewResult>(context.Result);
        Assert.Contains("request token present unknown", Assert.Single(_logger.Entries).Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OtherResults_AreNotChanged_AndNotLogged()
    {
        var http = Post(userId: "dsi-user-1", cookie: true, token: true);
        var result = new BadRequestResult();

        var context = await RunAsync(http, result);

        Assert.Same(result, context.Result);
        Assert.Empty(_logger.Entries);
    }

    private async Task<ResultExecutingContext> RunAsync(HttpContext http, IActionResult result)
    {
        var filter = new AntiforgeryFailureFilter(_logger,
            Options.Create(new AntiforgeryOptions { Cookie = { Name = CookieName }, FormFieldName = FormField }));
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var context = new ResultExecutingContext(actionContext, new List<IFilterMetadata>(), result, controller: new object());

        await filter.OnResultExecutionAsync(context, () =>
            Task.FromResult(new ResultExecutedContext(actionContext, new List<IFilterMetadata>(), context.Result, new object())));

        return context;
    }

    private static DefaultHttpContext Post(string? userId, bool cookie, bool token)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("cpd.example");
        http.Request.Path = JourneyPath;
        if (cookie) http.Request.Headers.Cookie = $"{CookieName}={TokenValue}";

        var form = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { ["answer"] = "x" };
        if (token) form[FormField] = TokenValue;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Features.Set<Microsoft.AspNetCore.Http.Features.IFormFeature>(
            new Microsoft.AspNetCore.Http.Features.FormFeature(new FormCollection(form)));

        if (userId is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
        }

        return http;
    }
}
