using System.Net;
using System.Security.Claims;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.IntegrationTests.Web;

public sealed class SingleSignInSessionTests
{
    private const string AuthCookieName = ".AspNetCore.Cookies";

    [Fact]
    public async Task ASignInOnASecondBrowser_SendsTheFirstBrowserToSignIn()
    {
        using var host = await BuildHostAsync(NewClock());
        var client = host.GetTestClient();
        var browserA = await SignInAsync(client, "user-1");

        var browserB = await SignInAsync(client, "user-1");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(client, browserA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, browserB)).StatusCode);
    }

    [Fact]
    public async Task ASlidingRenewal_KeepsTheUserSignedIn()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client, "user-1");

        clock.Advance(TimeSpan.FromMinutes(1));
        var renewing = await GetAsync(client, cookie);
        cookie = AuthCookieOf(renewing) ?? cookie;
        clock.Advance(TimeSpan.FromMinutes(1));
        var renewingAgain = await GetAsync(client, cookie);
        cookie = AuthCookieOf(renewingAgain) ?? cookie;
        var last = await GetAsync(client, cookie);

        Assert.NotNull(AuthCookieOf(renewing));
        Assert.NotNull(AuthCookieOf(renewingAgain));
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
    }

    [Fact]
    public async Task ASignInAfterARenewal_StillSendsTheFirstBrowserToSignIn()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var browserA = await SignInAsync(client, "user-1");
        clock.Advance(TimeSpan.FromMinutes(1));
        browserA = AuthCookieOf(await GetAsync(client, browserA)) ?? browserA;

        await SignInAsync(client, "user-1");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(client, browserA)).StatusCode);
    }

    [Fact]
    public async Task TwoDifferentUsers_KeepTheirSessions()
    {
        using var host = await BuildHostAsync(NewClock());
        var client = host.GetTestClient();

        var first = await SignInAsync(client, "user-1");
        var second = await SignInAsync(client, "user-2");

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, second)).StatusCode);
    }

    [Fact]
    public async Task WithTheSettingOff_BothBrowsersStaySignedIn()
    {
        using var host = await BuildHostAsync(NewClock(), singleSessionPerUser: "false");
        var client = host.GetTestClient();

        var browserA = await SignInAsync(client, "user-1");
        var browserB = await SignInAsync(client, "user-1");

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, browserA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, browserB)).StatusCode);
    }

    private static SteppableTimeProvider NewClock() => new(DateTimeOffset.UtcNow);

    private static async Task<string> SignInAsync(HttpClient client, string userId)
    {
        var response = await client.GetAsync("/sign-in?user=" + userId);

        return AuthCookieOf(response)
            ?? throw new Xunit.Sdk.XunitException("The sign-in response set no sign-in cookie.");
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request);
    }

    private static string? AuthCookieOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Where(value => value.StartsWith(AuthCookieName + "=", StringComparison.Ordinal))
                .Select(value => value.Split(';')[0])
                .FirstOrDefault()
            : null;

    private static Task<IHost> BuildHostAsync(SteppableTimeProvider clock, string? singleSessionPerUser = null) =>
        new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureAppConfiguration((_, config) =>
                {
                    var settings = new Dictionary<string, string?>
                    {
                        ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret",
                        ["DfeSignIn:ClientId"] = "CheckPerformanceData",
                        ["DfeSignIn:Audience"] = "signin.education.gov.uk",
                        ["DfeSignIn:MetadataAddress"] = "https://oidc.signin.example/.well-known/openid-configuration",
                        ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
                    };
                    if (singleSessionPerUser is not null)
                        settings["DfeSignIn:SingleSessionPerUser"] = singleSessionPerUser;
                    config.AddInMemoryCollection(settings);
                });
                web.ConfigureServices((context, services) =>
                {
                    services.AddDistributedMemoryCache();
                    services.AddDfeSignInAuthentication(context.Configuration, context.HostingEnvironment);
                    services.Configure<CookieAuthenticationOptions>(
                        CookieAuthenticationDefaults.AuthenticationScheme, options => options.TimeProvider = clock);
                });
                web.Configure(app =>
                {
                    app.UseAuthentication();
                    app.Run(async context =>
                    {
                        if (context.Request.Path == "/sign-in")
                        {
                            var identity = new ClaimsIdentity(
                                [new Claim(ClaimTypes.NameIdentifier, context.Request.Query["user"].ToString())],
                                CookieAuthenticationDefaults.AuthenticationScheme);
                            await context.SignInAsync(
                                CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
                            return;
                        }

                        context.Response.StatusCode = context.User.Identity?.IsAuthenticated == true
                            ? StatusCodes.Status200OK
                            : StatusCodes.Status401Unauthorized;
                    });
                });
            })
            .StartAsync();
}
