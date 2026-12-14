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
    [InlineData(null, null, 0.5, false)]
    [InlineData(null, null, 1, true)]
    [InlineData(null, null, 14, true)]
    [InlineData("5", null, 4, false)]
    [InlineData("5", null, 5, true)]
    [InlineData("1", null, 1, true)]
    [InlineData("1439", "1440", 1438, false)]
    [InlineData("1439", "1440", 1439, true)]
    public async Task Request_RenewsTheCookie_WhenTheRenewalIntervalHasPassed(
        string? renewalIntervalMinutes, string? idleTimeoutMinutes, double elapsedMinutes, bool expected)
    {
        using var provider = BuildProvider(renewalIntervalMinutes, idleTimeoutMinutes);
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
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1440")]
    public void OutOfRangeRenewalInterval_StopsRegistration(string renewalIntervalMinutes)
    {
        var exception = Assert.Throws<ValidationException>(() => BuildProvider(renewalIntervalMinutes));

        Assert.Contains(RenewalIntervalKey, exception.Message);
    }

    [Theory]
    [InlineData("10", "10")]
    [InlineData("11", "10")]
    [InlineData("30", null)]
    public void RenewalIntervalNotLessThanTheIdleTimeout_StopsRegistration(
        string renewalIntervalMinutes, string? idleTimeoutMinutes)
    {
        var exception = Assert.Throws<ValidationException>(
            () => BuildProvider(renewalIntervalMinutes, idleTimeoutMinutes));

        Assert.Contains(RenewalIntervalKey, exception.Message);
        Assert.Contains("DfeSignIn:IdleTimeoutMinutes", exception.Message);
    }

    [Fact]
    public void RenewalIntervalOneLessThanTheIdleTimeout_IsAccepted()
    {
        using var provider = BuildProvider(renewalIntervalMinutes: "9", idleTimeoutMinutes: "10");

        Assert.Equal(TimeSpan.FromMinutes(10), CookieOptions(provider).ExpireTimeSpan);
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

    private static ServiceProvider BuildProvider(string? renewalIntervalMinutes, string? idleTimeoutMinutes = null)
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

        if (idleTimeoutMinutes is not null)
        {
            values["DfeSignIn:IdleTimeoutMinutes"] = idleTimeoutMinutes;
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
