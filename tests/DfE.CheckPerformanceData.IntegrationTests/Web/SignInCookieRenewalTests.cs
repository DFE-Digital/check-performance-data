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

public sealed class SignInCookieRenewalTests
{
    private const string AuthCookieName = ".AspNetCore.Cookies";

    [Theory]
    [InlineData(14, 16.5)]
    [InlineData(2, 28.5)]
    public async Task RequestsLessThanTwentyNineMinutesApart_KeepTheUserSignedIn(
        double firstRequestMinutes, double gapMinutes)
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromMinutes(firstRequestMinutes));
        var first = await GetAsync(client, cookie);
        clock.Advance(TimeSpan.FromMinutes(gapMinutes));
        var second = await GetAsync(client, cookie);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task AGapOfJustUnderTwentyNineMinutes_AfterARequestThatDoesNotRenew_KeepsTheUserSignedIn()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromMinutes(1));
        var renewing = await GetAsync(client, cookie);
        cookie = AuthCookieOf(renewing) ?? cookie;
        clock.Advance(TimeSpan.FromSeconds(30));
        var notRenewing = await GetAsync(client, cookie);
        clock.Advance(TimeSpan.FromMinutes(28.9));
        var last = await GetAsync(client, cookie);

        Assert.NotNull(AuthCookieOf(renewing));
        Assert.Null(AuthCookieOf(notRenewing));
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
    }

    [Fact]
    public async Task ARenewedCookie_StillExpiresAfterTheIdleTimeout()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromMinutes(1));
        var renewing = await GetAsync(client, cookie);
        cookie = AuthCookieOf(renewing) ?? cookie;
        clock.Advance(TimeSpan.FromMinutes(31));
        var response = await GetAsync(client, cookie);

        Assert.NotNull(AuthCookieOf(renewing));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AUserIdleForLongerThanTheIdleTimeout_IsSignedOut()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromMinutes(31));
        var response = await GetAsync(client, cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ARequestBeforeTheRenewalInterval_DoesNotRenewTheCookie()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromSeconds(30));
        var response = await GetAsync(client, cookie);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(AuthCookieOf(response));
    }

    [Fact]
    public async Task ARequestAfterTheRenewalInterval_RenewsTheCookie()
    {
        var clock = NewClock();
        using var host = await BuildHostAsync(clock);
        var client = host.GetTestClient();
        var cookie = await SignInAsync(client);

        clock.Advance(TimeSpan.FromMinutes(1));
        var response = await GetAsync(client, cookie);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(AuthCookieOf(response));
    }

    // DistributedCacheTicketStore compares expiry with the real clock, so these tests do not exercise the cache entry's own expiry.
    private static SteppableTimeProvider NewClock() => new(DateTimeOffset.UtcNow);

    private static async Task<string> SignInAsync(HttpClient client)
    {
        var response = await client.GetAsync("/sign-in");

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

    private static Task<IHost> BuildHostAsync(SteppableTimeProvider clock) =>
        new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret",
                        ["DfeSignIn:ClientId"] = "CheckPerformanceData",
                        ["DfeSignIn:Audience"] = "signin.education.gov.uk",
                        ["DfeSignIn:MetadataAddress"] = "https://oidc.signin.example/.well-known/openid-configuration",
                        ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
                    }));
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
                                [new Claim(ClaimTypes.NameIdentifier, "user-1")],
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
