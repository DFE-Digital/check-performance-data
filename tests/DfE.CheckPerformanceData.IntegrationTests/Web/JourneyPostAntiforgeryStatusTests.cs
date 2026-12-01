using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DfE.CheckPerformanceData.Web.Startup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.IntegrationTests.Web;

// Issue #993: a journey POST with a missing or stale antiforgery token gets a 400 from
// [ValidateAntiForgeryToken]. UseStatusCodePagesWithReExecute("/Home/NotFound") then re-runs the
// request and HomeController.NotFound sets 404, so the user sees "Page not found" and the request
// log records 404. The host below uses the same antiforgery and status-code setup as the app.
public sealed class JourneyPostAntiforgeryStatusTests
{
    private const string FormPath = "/journey-form";
    private const string PostPath = "/Journey/00000000-0000-0000-0000-000000000001/page/reason";

    [Fact]
    public async Task JourneyPost_WithValidToken_Succeeds()
    {
        using var host = await BuildHostAsync();
        var client = host.GetTestClient();

        var (cookie, token) = await GetFormTokensAsync(client);
        var response = await PostAsync(client, cookie, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Pins the current behaviour from issue #993. When the fix returns 400 for a failed token,
    // change the expected status to 400 and keep the body check.
    [Fact]
    public async Task JourneyPost_WithMissingToken_IsMaskedAs404PageNotFound()
    {
        using var host = await BuildHostAsync();
        var client = host.GetTestClient();

        var (cookie, _) = await GetFormTokensAsync(client);
        var response = await PostAsync(client, cookie, token: null);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Page not found", body);
    }

    [Fact]
    public async Task JourneyPost_WithStaleCookie_IsMaskedAs404PageNotFound()
    {
        using var host = await BuildHostAsync();
        var client = host.GetTestClient();

        var (_, token) = await GetFormTokensAsync(client);
        var response = await PostAsync(client, cookie: null, token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<(string Cookie, string Token)> GetFormTokensAsync(HttpClient client)
    {
        using var request = ForwardedHttps(new HttpRequestMessage(HttpMethod.Get, FormPath));
        using var response = await client.SendAsync(request);
        var token = await response.Content.ReadAsStringAsync();

        var setCookie = response.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        return (setCookie.Split(';')[0], token);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string? cookie, string? token)
    {
        using var request = ForwardedHttps(new HttpRequestMessage(HttpMethod.Post, PostPath));
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        var fields = new List<KeyValuePair<string, string>> { new("pageId", "reason") };
        if (token is not null)
        {
            fields.Add(new("__RequestVerificationToken", token));
        }

        request.Content = new FormUrlEncodedContent(fields);
        return await client.SendAsync(request);
    }

    private static HttpRequestMessage ForwardedHttps(HttpRequestMessage request)
    {
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "public.example");
        return request;
    }

    private static async Task<IHost> BuildHostAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.AddCpdCoreWeb();
        builder.Services.AddDataProtection();
        builder.Services.AddControllers().AddApplicationPart(typeof(JourneyPostProbeController).Assembly);
        builder.WebHost.UseTestServer();

        builder.Services.AddAuthentication(AlwaysSignedInHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, AlwaysSignedInHandler>(
                AlwaysSignedInHandler.SchemeName, _ => { });

        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.5");
            await next();
        });
        app.UseForwardedHeaders();
        app.UseRouting();
        app.UseStatusCodePagesWithReExecute("/Home/NotFound");
        app.UseAuthentication();
        app.UseAuthorization();

        // Any verb, like HomeController.NotFound: the re-executed request keeps the original POST.
        app.Map("/Home/NotFound", context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return context.Response.WriteAsync("Page not found");
        });

        app.MapGet(FormPath, context =>
        {
            var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
            return context.Response.WriteAsync(tokens.RequestToken!);
        });

        app.MapControllers();

        await app.StartAsync();
        return app;
    }

    private sealed class AlwaysSignedInHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "AlwaysSignedInJourneyPost";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "probe")], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}

// A plain Controller, like JourneyController. [ApiController] would write a ProblemDetails body, and
// UseStatusCodePagesWithReExecute only re-executes a 4xx response that has no body.
public sealed class JourneyPostProbeController : Controller
{
    [HttpPost("/Journey/{windowId}/page/{pageId}")]
    [ValidateAntiForgeryToken]
    public IActionResult PagePost(Guid windowId, string pageId) => Ok();
}
