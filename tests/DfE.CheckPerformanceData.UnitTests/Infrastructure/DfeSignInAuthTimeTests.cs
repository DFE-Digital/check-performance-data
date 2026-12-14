using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.ClaimsEnrichment;
using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed partial class DfeSignInAuthTimeTests
{
    private const string IdleTimeoutKey = "DfeSignIn:IdleTimeoutMinutes";
    private const string ToleranceKey = "DfeSignIn:SignInAgeToleranceMinutes";
    private const string RequireAuthTimeKey = "DfeSignIn:RequireAuthTime";
    private const string SignInAgainLocation = "/Account/SignInAgain";
    private const string AcceptedWithoutAuthTimeMessage =
        "Accepted an ID token with no usable auth_time claim, because DfeSignIn:RequireAuthTime is false.";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    [Theory]
    [InlineData(0, true)]
    [InlineData(30 * 60, true)]
    [InlineData(35 * 60, true)]
    [InlineData(35 * 60 + 1, false)]
    [InlineData(24 * 60 * 60, false)]
    public void Check_ComparesAuthTimeWithTheLimitPlusTheTolerance(int ageSeconds, bool expected)
    {
        var token = TokenWithAuthTime((Now.ToUnixTimeSeconds() - ageSeconds).ToString(CultureInfo.InvariantCulture));

        var check = SignInAge.Check(token, Limit, Tolerance, Now);

        Assert.Equal(expected ? SignInAgeResult.WithinLimit : SignInAgeResult.TooOld, check.Result);
        Assert.Equal(TimeSpan.FromSeconds(ageSeconds), check.Age);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-number")]
    [InlineData("-1")]
    [InlineData("99999999999999")]
    [InlineData("99999999999999999999")]
    public void Check_ReportsATokenWithNoUsableAuthTime(string? authTime)
    {
        var check = SignInAge.Check(TokenWithAuthTime(authTime), Limit, Tolerance, Now);

        Assert.Equal(SignInAgeResult.NoUsableAuthTime, check.Result);
        Assert.Null(check.Age);
    }

    [Fact]
    public void DefaultCheck_IsNotWithinTheLimit()
    {
        Assert.NotEqual(SignInAgeResult.WithinLimit, default(SignInAgeCheck).Result);
    }

    [Fact]
    public void Check_ReportsAMissingToken()
    {
        var check = SignInAge.Check(null, Limit, Tolerance, Now);

        Assert.Equal(SignInAgeResult.NoUsableAuthTime, check.Result);
        Assert.Null(check.Age);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(34)]
    public async Task TokenValidated_AcceptsARecentSignIn(int ageMinutes)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(ageMinutes));

        await context.Options.Events.TokenValidated(context);

        Assert.Null(context.Result);
        await enrichment.Received(1).EnrichAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [InlineData(36)]
    [InlineData(600)]
    public async Task TokenValidated_RefusesAnOldSignIn(int ageMinutes)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(ageMinutes));

        await context.Options.Events.TokenValidated(context);

        AssertSentToSignInAgain(context);
        await enrichment.DidNotReceive().EnrichAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Fact]
    public async Task TokenValidated_RefusesASignInWithNoAuthTimeWhenRequired()
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment, requireAuthTime: "true");
        var context = TokenValidatedContextFor(provider, authTime: null);

        await context.Options.Events.TokenValidated(context);

        AssertSentToSignInAgain(context);
        await enrichment.DidNotReceive().EnrichAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task TokenValidated_AcceptsASignInWithNoAuthTimeWhenNotRequired(string? requireAuthTime)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        var logs = new RecordingLoggerProvider();
        using var provider = BuildProvider(enrichment, requireAuthTime: requireAuthTime, logs: logs);
        var context = TokenValidatedContextFor(provider, authTime: null);

        await context.Options.Events.TokenValidated(context);

        Assert.Null(context.Result);
        await enrichment.Received(1).EnrichAsync(Arg.Any<ClaimsPrincipal>());
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Level == LogLevel.Warning);
        AssertOneAcceptedWithoutAuthTimeLine(logs);
    }

    [Fact]
    public async Task TokenValidated_AcceptsTheClaimsDfeSignInTestReturnedOn9December2026()
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        var logs = new RecordingLoggerProvider();
        using var provider = BuildProvider(enrichment, logs: logs);
        var context = TokenValidatedContextFor(provider, DfeSignInTestIdToken());

        await context.Options.Events.TokenValidated(context);

        Assert.Null(context.Result);
        await enrichment.Received(1).EnrichAsync(Arg.Any<ClaimsPrincipal>());
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Level == LogLevel.Warning);
        AssertOneAcceptedWithoutAuthTimeLine(logs);
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Message.Contains("test.user@example.invalid"));
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Message.Contains("00000000-0000-0000-0000-000000000000"));
    }

    [Fact]
    public async Task TokenValidated_DoesNotLogAnAcceptedSignInWithAnAuthTimeWithinTheLimit()
    {
        var logs = new RecordingLoggerProvider();
        using var provider = BuildProvider(EnrichmentThatReturnsAnIdentity(), logs: logs);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(1));

        await context.Options.Events.TokenValidated(context);

        Assert.Null(context.Result);
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Message == AcceptedWithoutAuthTimeMessage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task TokenValidated_RefusesAnOldSignInWhenNotRequired(string? requireAuthTime)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment, requireAuthTime: requireAuthTime);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(600));

        await context.Options.Events.TokenValidated(context);

        AssertSentToSignInAgain(context);
        await enrichment.DidNotReceive().EnrichAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [InlineData(nameof(SignInAgeResult.WithinLimit), false, false)]
    [InlineData(nameof(SignInAgeResult.WithinLimit), true, false)]
    [InlineData(nameof(SignInAgeResult.TooOld), false, true)]
    [InlineData(nameof(SignInAgeResult.TooOld), true, true)]
    [InlineData(nameof(SignInAgeResult.NoUsableAuthTime), false, false)]
    [InlineData(nameof(SignInAgeResult.NoUsableAuthTime), true, true)]
    public void IsRefused_RefusesAMissingAuthTimeOnlyWhenRequired(
        string resultName, bool requireAuthTime, bool expected)
    {
        Assert.Equal(expected, SignInAge.IsRefused(Enum.Parse<SignInAgeResult>(resultName), requireAuthTime));
    }

    [Fact]
    public async Task TokenValidated_UsesTheConfiguredIdleTimeoutAsTheLimit()
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment, idleTimeoutMinutes: "45");
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(40));

        await context.Options.Events.TokenValidated(context);

        Assert.Null(context.Result);
    }

    [Theory]
    [InlineData("0", 29, true)]
    [InlineData("0", 31, false)]
    [InlineData("20", 49, true)]
    [InlineData("20", 51, false)]
    public async Task TokenValidated_UsesTheConfiguredTolerance(string toleranceMinutes, int ageMinutes, bool accepted)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment, toleranceMinutes: toleranceMinutes);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(ageMinutes));

        await context.Options.Events.TokenValidated(context);

        Assert.Equal(accepted, context.Result is null);
    }

    [Theory]
    [InlineData(35 * 60 - 10, true)]
    [InlineData(35 * 60 + 10, false)]
    public async Task TokenValidated_UsesTheDefaultToleranceWhenNoneIsConfigured(int ageSeconds, bool accepted)
    {
        var enrichment = EnrichmentThatReturnsAnIdentity();
        using var provider = BuildProvider(enrichment);
        var context = TokenValidatedContextFor(provider, AuthTimeSecondsAgo(ageSeconds));

        await context.Options.Events.TokenValidated(context);

        Assert.Equal(accepted, context.Result is null);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("60")]
    public void BoundaryTolerance_IsAccepted(string toleranceMinutes)
    {
        using var provider = BuildProvider(EnrichmentThatReturnsAnIdentity(), toleranceMinutes: toleranceMinutes);

        Assert.NotNull(provider);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("61")]
    public void OutOfRangeTolerance_StopsRegistration(string toleranceMinutes)
    {
        var exception = Assert.Throws<ValidationException>(
            () => BuildProvider(EnrichmentThatReturnsAnIdentity(), toleranceMinutes: toleranceMinutes));

        Assert.Contains("DfeSignIn:SignInAgeToleranceMinutes", exception.Message);
    }

    [Fact]
    public async Task TokenValidated_LogsWhyASignInWithNoAuthTimeIsRefused()
    {
        var logs = new RecordingLoggerProvider();
        using var provider = BuildProvider(EnrichmentThatReturnsAnIdentity(), requireAuthTime: "true", logs: logs);
        var context = TokenValidatedContextFor(provider, authTime: null);

        await context.Options.Events.TokenValidated(context);

        var entry = Assert.Single(logs.Logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(nameof(SignInAgeResult.NoUsableAuthTime), entry.Message);
        Assert.Contains("no usable auth_time claim", entry.Message);
        Assert.DoesNotContain("null", entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Message == AcceptedWithoutAuthTimeMessage);
    }

    [Fact]
    public async Task TokenValidated_LogsWhyAnOldSignInIsRefused()
    {
        var logs = new RecordingLoggerProvider();
        using var provider = BuildProvider(EnrichmentThatReturnsAnIdentity(), logs: logs);
        var context = TokenValidatedContextFor(provider, AuthTimeMinutesAgo(600));

        await context.Options.Events.TokenValidated(context);

        var entry = Assert.Single(logs.Logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(nameof(SignInAgeResult.TooOld), entry.Message);
        Assert.Contains("600 minutes old", entry.Message);
        Assert.DoesNotContain(logs.Logger.Entries, e => e.Message == AcceptedWithoutAuthTimeMessage);
    }

    [Theory]
    [InlineData("docs/technical/local-development/dsi.json")]
    [InlineData("docs/technical/local-development/dsi-docker.json")]
    public void MockIdentityProviderToken_PassesTheCheck(string relativePath)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot, relativePath));
        var match = IdTokenPattern().Match(source);
        Assert.True(match.Success, "No id_token found in " + relativePath);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(match.Groups[1].Value);

        Assert.Equal(SignInAgeResult.WithinLimit, SignInAge.Check(token, Limit, Tolerance, DateTimeOffset.UtcNow).Result);
    }

    [GeneratedRegex(@"id_token\\?"":\s*\\?""(eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*)")]
    private static partial Regex IdTokenPattern();

    private static void AssertOneAcceptedWithoutAuthTimeLine(RecordingLoggerProvider logs)
    {
        var entry = Assert.Single(logs.Logger.Entries, e => e.Message == AcceptedWithoutAuthTimeMessage);
        Assert.Equal(LogLevel.Information, entry.Level);
    }

    private static void AssertSentToSignInAgain(TokenValidatedContext context)
    {
        Assert.NotNull(context.Result);
        Assert.True(context.Result.Handled);
        Assert.Equal(SignInAgainLocation, context.Response.Headers.Location.ToString());
    }

    private static string AuthTimeMinutesAgo(int minutes) => AuthTimeSecondsAgo(minutes * 60);

    private static string AuthTimeSecondsAgo(int seconds) =>
        DateTimeOffset.UtcNow.AddSeconds(-seconds).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    private static JwtSecurityToken TokenWithAuthTime(string? authTime) =>
        new(claims: authTime is null ? [] : [new Claim("auth_time", authTime)]);

    private static IClaimsEnrichmentService EnrichmentThatReturnsAnIdentity()
    {
        var enrichment = Substitute.For<IClaimsEnrichmentService>();
        enrichment.EnrichAsync(Arg.Any<ClaimsPrincipal>()).Returns(new ClaimsIdentity());
        return enrichment;
    }

    private static JwtSecurityToken DfeSignInTestIdToken() =>
        new(claims:
        [
            new Claim("email", "test.user@example.invalid"),
            new Claim("sub", "00000000-0000-0000-0000-000000000000"),
            new Claim("given_name", "Test"),
            new Claim("family_name", "User"),
            new Claim("organisation", "{\"id\":\"00000000-0000-0000-0000-000000000001\"}"),
            new Claim("sid", "fake-session-id"),
            new Claim("at_hash", "fake-access-token-hash"),
            new Claim("aud", "signin.education.gov.uk"),
            new Claim("exp", Now.AddMinutes(5).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new Claim("iat", Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new Claim("iss", "https://oidc.signin.example"),
        ]);

    private static TokenValidatedContext TokenValidatedContextFor(IServiceProvider provider, string? authTime) =>
        TokenValidatedContextFor(provider, TokenWithAuthTime(authTime));

    private static TokenValidatedContext TokenValidatedContextFor(IServiceProvider provider, JwtSecurityToken idToken)
    {
        var options = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        var scheme = new AuthenticationScheme(
            OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));

        return new TokenValidatedContext(
            new DefaultHttpContext { RequestServices = provider }, scheme, options,
            new ClaimsPrincipal(new ClaimsIdentity()), new AuthenticationProperties())
        {
            SecurityToken = idToken,
        };
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public RecordingLogger<object> Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) => Logger;

        public void Dispose()
        {
        }
    }

    private static ServiceProvider BuildProvider(
        IClaimsEnrichmentService enrichment,
        string? idleTimeoutMinutes = null,
        string? toleranceMinutes = null,
        string? requireAuthTime = null,
        ILoggerProvider? logs = null)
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

        if (toleranceMinutes is not null)
        {
            values[ToleranceKey] = toleranceMinutes;
        }

        if (requireAuthTime is not null)
        {
            values[RequireAuthTimeKey] = requireAuthTime;
        }

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            if (logs is not null)
            {
                builder.AddProvider(logs);
            }
        });
        services.AddDataProtection();
        services.AddDistributedMemoryCache();
        services.AddSingleton(enrichment);
        services.AddSingleton(Substitute.For<IOrganisationLoginRecorder>());
        services.AddDfeSignInAuthentication(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            Substitute.For<IHostEnvironment>());
        services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://oidc.signin.example/auth" }));
        return services.BuildServiceProvider();
    }

    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
