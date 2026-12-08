using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using DfE.CheckPerformanceData.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed class DfeSignInCookieRenewalTests
{
    private const string RenewalIntervalKey = "DfeSignIn:RenewalIntervalMinutes";

    [Theory]
    [InlineData(null, 0.5, false)]
    [InlineData(null, 1, true)]
    [InlineData(null, 14, true)]
    [InlineData("5", 4, false)]
    [InlineData("5", 5, true)]
    public async Task Request_RenewsTheCookie_WhenTheRenewalIntervalHasPassed(
        string? renewalIntervalMinutes, double elapsedMinutes, bool expected)
    {
        using var provider = BuildProvider(renewalIntervalMinutes);
        var context = SlidingContext(provider, TimeSpan.FromMinutes(elapsedMinutes), frameworkDecision: false);

        await context.Options.Events.CheckSlidingExpiration(context);

        Assert.Equal(expected, context.ShouldRenew);
    }

    [Fact]
    public async Task FrameworkDecisionToRenew_IsKept()
    {
        using var provider = BuildProvider(renewalIntervalMinutes: "20");
        var context = SlidingContext(provider, TimeSpan.FromMinutes(16), frameworkDecision: true);

        await context.Options.Events.CheckSlidingExpiration(context);

        Assert.True(context.ShouldRenew);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1440")]
    public void RenewalIntervalAtARangeBound_IsAccepted(string renewalIntervalMinutes)
    {
        using var provider = BuildProvider(renewalIntervalMinutes);

        Assert.NotNull(CookieOptions(provider).Events.OnCheckSlidingExpiration);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1441")]
    public void OutOfRangeRenewalInterval_StopsRegistration(string renewalIntervalMinutes)
    {
        var exception = Assert.Throws<ValidationException>(() => BuildProvider(renewalIntervalMinutes));

        Assert.Contains(RenewalIntervalKey, exception.Message);
    }

    private static CookieSlidingExpirationContext SlidingContext(
        IServiceProvider provider, TimeSpan elapsed, bool frameworkDecision)
    {
        var options = CookieOptions(provider);
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity()), CookieAuthenticationDefaults.AuthenticationScheme);

        return new CookieSlidingExpirationContext(
            new DefaultHttpContext(), scheme, options, ticket, elapsed, options.ExpireTimeSpan - elapsed)
        {
            ShouldRenew = frameworkDecision,
        };
    }

    private static CookieAuthenticationOptions CookieOptions(IServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

    private static ServiceProvider BuildProvider(string? renewalIntervalMinutes)
    {
        var values = new Dictionary<string, string?>
        {
            ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret",
            ["DfeSignIn:ClientId"] = "CheckPerformanceData",
            ["DfeSignIn:Audience"] = "signin.education.gov.uk",
            ["DfeSignIn:MetadataAddress"] = "https://oidc.signin.example/.well-known/openid-configuration",
            ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
        };
        if (renewalIntervalMinutes is not null)
        {
            values[RenewalIntervalKey] = renewalIntervalMinutes;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDistributedMemoryCache();
        services.AddDfeSignInAuthentication(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            Substitute.For<IHostEnvironment>());
        return services.BuildServiceProvider();
    }
}
