using System.ComponentModel.DataAnnotations;
using System.Web;
using DfE.CheckPerformanceData.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed class DfeSignInIdleTimeoutTests
{
    private const string IdleTimeoutKey = "DfeSignIn:IdleTimeoutMinutes";

    [Fact]
    public void WithNoSetting_CookieExpiryAndMaxAgeAreBothThirtyMinutes()
    {
        using var provider = BuildProvider(idleTimeoutMinutes: null);

        var cookie = CookieOptions(provider);
        Assert.Equal(TimeSpan.FromMinutes(30), cookie.ExpireTimeSpan);
        Assert.True(cookie.SlidingExpiration);
        Assert.Equal(TimeSpan.FromMinutes(30), OidcOptions(provider).MaxAge);
    }

    [Fact]
    public void WithASetting_CookieExpiryAndMaxAgeBothFollowIt()
    {
        using var provider = BuildProvider(idleTimeoutMinutes: "45");

        Assert.Equal(TimeSpan.FromMinutes(45), CookieOptions(provider).ExpireTimeSpan);
        Assert.Equal(TimeSpan.FromMinutes(45), OidcOptions(provider).MaxAge);
    }

    [Theory]
    [InlineData(null, "1800")]
    [InlineData("45", "2700")]
    public async Task Challenge_SendsMaxAgeInSeconds_AndNoPrompt(string? idleTimeoutMinutes, string expectedMaxAge)
    {
        using var provider = BuildProvider(idleTimeoutMinutes);
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = "GET";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("check-performance-data.education.gov.uk");
        context.Request.Path = "/LandingPage";

        await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme);

        var location = new Uri(context.Response.Headers.Location.ToString());
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("oidc.signin.example", location.Host);
        Assert.Equal(expectedMaxAge, query["max_age"]);
        Assert.Null(query["prompt"]);
    }

    [Theory]
    [InlineData("2", 2)]
    [InlineData("1440", 1440)]
    public void SettingAtARangeBound_IsAccepted(string idleTimeoutMinutes, int expectedMinutes)
    {
        using var provider = BuildProvider(idleTimeoutMinutes);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), CookieOptions(provider).ExpireTimeSpan);
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), OidcOptions(provider).MaxAge);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1")]
    [InlineData("1441")]
    public void OutOfRangeSetting_StopsRegistration(string idleTimeoutMinutes)
    {
        var exception = Assert.Throws<ValidationException>(() => BuildProvider(idleTimeoutMinutes));

        Assert.Contains(IdleTimeoutKey, exception.Message);
    }

    private static CookieAuthenticationOptions CookieOptions(IServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

    private static OpenIdConnectOptions OidcOptions(IServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

    private static ServiceProvider BuildProvider(string? idleTimeoutMinutes)
    {
        var values = new Dictionary<string, string?>
        {
            ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret",
            ["DfeSignIn:ClientId"] = "CheckPerformanceData",
            ["DfeSignIn:Audience"] = "signin.education.gov.uk",
            ["DfeSignIn:MetadataAddress"] = "https://oidc.signin.example/.well-known/openid-configuration",
            ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
        };
        if (idleTimeoutMinutes is not null)
        {
            values[IdleTimeoutKey] = idleTimeoutMinutes;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDistributedMemoryCache();
        services.AddDfeSignInAuthentication(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            Substitute.For<IHostEnvironment>());
        // The handler's post-configure builds a manager that fetches metadata; replace it.
        services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://oidc.signin.example/auth" }));
        return services.BuildServiceProvider();
    }
}
