using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed class DfeSignInTokenChecksTests
{
    private const string Production = "Production";
    private const string Development = "Development";
    private const string HttpsMetadata = "https://oidc.signin.example/.well-known/openid-configuration";
    private const string HttpMetadata = "http://localhost:8000/.well-known/openid-configuration";
    private const string AllowUnvalidatedTokensKey = "DfeSignIn:AllowUnvalidatedTokens";
    private const string RequireHttpsMetadataKey = "DfeSignIn:RequireHttpsMetadata";
    private const string CallbackPath = "/auth/callback";
    private const string NoAccessPath = "/Account/NoAccess";
    private const string MadeUpToken = "made-up-token-value";

    [Fact]
    public void Production_WithHttpsMetadata_ChecksEveryTokenProperty()
    {
        var options = OidcOptions(Production, HttpsMetadata);

        AssertChecksAreOn(options);
        Assert.True(options.RequireHttpsMetadata);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void Development_WithHttpMetadata_ChecksEveryTokenPropertyUnlessAllowed(string? allow)
    {
        var options = OidcOptions(Development, HttpMetadata, requireHttps: "false", allow: allow);

        AssertChecksAreOn(options);
        Assert.False(options.RequireHttpsMetadata);
    }

    [Fact]
    public void Development_WithHttpMetadataAndAllowUnvalidatedTokens_RelaxesTheChecks()
    {
        var options = OidcOptions(Development, HttpMetadata, requireHttps: "false", allow: "true");

        Assert.False(options.TokenValidationParameters.ValidateIssuer);
        Assert.False(options.TokenValidationParameters.ValidateAudience);
        Assert.False(options.TokenValidationParameters.ValidateLifetime);
        Assert.False(options.TokenValidationParameters.RequireSignedTokens);
        Assert.False(options.ProtocolValidator.RequireNonce);
        Assert.False(options.RequireHttpsMetadata);
    }

    [Fact]
    public void Development_WithHttpsMetadataAndAllowUnvalidatedTokens_ChecksEveryTokenProperty()
    {
        var options = OidcOptions(Development, HttpsMetadata, allow: "true");

        AssertChecksAreOn(options);
    }

    [Theory]
    [InlineData("Production", HttpsMetadata)]
    [InlineData("Production", HttpMetadata)]
    [InlineData("QA", HttpsMetadata)]
    [InlineData("QA", HttpMetadata)]
    [InlineData("Preproduction", HttpsMetadata)]
    [InlineData("Preproduction", HttpMetadata)]
    [InlineData("Review", HttpsMetadata)]
    [InlineData("Review", HttpMetadata)]
    public void OutsideDevelopment_AllowUnvalidatedTokens_StopsTheService(string environmentName, string metadata)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => OidcOptions(environmentName, metadata, allow: "true"));

        Assert.Contains(AllowUnvalidatedTokensKey, exception.Message);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("QA")]
    [InlineData("Preproduction")]
    [InlineData("Review")]
    public void OutsideDevelopment_PlainHttpMetadataSetting_StopsTheService(string environmentName)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => OidcOptions(environmentName, HttpsMetadata, requireHttps: "false"));

        Assert.Contains(RequireHttpsMetadataKey, exception.Message);
    }

    [Theory]
    [InlineData(Production, HttpsMetadata, null)]
    [InlineData(Development, HttpMetadata, "true")]
    public void Callback_RefusesAnIdToken(string environmentName, string metadata, string? allow)
    {
        var context = ReceiveMessage(environmentName, metadata, allow, new OpenIdConnectMessage { IdToken = MadeUpToken });

        AssertRefused(context);
    }

    [Theory]
    [InlineData(Production, HttpsMetadata, null)]
    [InlineData(Development, HttpMetadata, "true")]
    public void Callback_RefusesAnAccessToken(string environmentName, string metadata, string? allow)
    {
        var context = ReceiveMessage(environmentName, metadata, allow, new OpenIdConnectMessage { AccessToken = MadeUpToken });

        AssertRefused(context);
    }

    [Theory]
    [InlineData(Production, HttpsMetadata, null)]
    [InlineData(Development, HttpMetadata, "true")]
    public void Callback_AcceptsAnAuthorisationCodeOnly(string environmentName, string metadata, string? allow)
    {
        var context = ReceiveMessage(environmentName, metadata, allow, new OpenIdConnectMessage { Code = "made-up-code" });

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task CallbackPost_WithAnIdToken_EndsOnTheNoAccessPageWithoutASignIn()
    {
        Exception? failure = null;
        using var provider = BuildProvider(Production, HttpsMetadata, requireHttps: null, allow: null, services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            {
                var original = o.Events.OnRemoteFailure;
                o.Events.OnRemoteFailure = ctx =>
                {
                    failure = ctx.Failure;
                    return original(ctx);
                };
            }));
        var http = CallbackPostWithAnIdToken(provider);

        var handled = await HandleRequest(provider, http);

        Assert.True(handled);
        Assert.Equal(NoAccessPath, http.Response.Headers.Location.ToString());
        Assert.DoesNotContain(
            http.Response.Headers.SetCookie.ToArray(),
            cookie => cookie!.StartsWith(CookieAuthenticationDefaults.CookiePrefix, StringComparison.Ordinal));
        Assert.Equal(DfeSignInTokenChecks.CallbackRefusalMessage, failure?.Message);
    }

    private static void AssertChecksAreOn(OpenIdConnectOptions options)
    {
        var parameters = options.TokenValidationParameters;
        Assert.True(parameters.ValidateIssuer);
        Assert.True(parameters.ValidateAudience);
        Assert.True(parameters.ValidateLifetime);
        Assert.True(parameters.RequireSignedTokens);
        Assert.Null(parameters.SignatureValidator);
        Assert.True(options.ProtocolValidator.RequireNonce);
    }

    private static void AssertRefused(MessageReceivedContext context)
    {
        Assert.NotNull(context.Result);
        Assert.Equal(DfeSignInTokenChecks.CallbackRefusalMessage, context.Result.Failure?.Message);
    }

    private static MessageReceivedContext ReceiveMessage(
        string environmentName, string metadata, string? allow, OpenIdConnectMessage message)
    {
        using var provider = BuildProvider(
            environmentName, metadata, requireHttps: allow is null ? null : "false", allow);
        var options = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        var scheme = new AuthenticationScheme(
            OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));
        var context = new MessageReceivedContext(
            new DefaultHttpContext { RequestServices = provider }, scheme, options, new AuthenticationProperties())
        {
            ProtocolMessage = message,
        };

        options.Events.MessageReceived(context).GetAwaiter().GetResult();
        return context;
    }

    private static DefaultHttpContext CallbackPostWithAnIdToken(IServiceProvider provider)
    {
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Method = HttpMethods.Post;
        http.Request.Scheme = Uri.UriSchemeHttps;
        http.Request.Host = new HostString("check-performance-data.education.gov.uk");
        http.Request.Path = CallbackPath;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Form = new Microsoft.AspNetCore.Http.FormCollection(
            new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                ["id_token"] = MadeUpToken,
                ["state"] = "made-up-state",
            });
        return http;
    }

    private static async Task<bool> HandleRequest(IServiceProvider provider, HttpContext http)
    {
        var handlers = provider.GetRequiredService<IAuthenticationHandlerProvider>();
        var handler = await handlers.GetHandlerAsync(http, OpenIdConnectDefaults.AuthenticationScheme);
        return await ((IAuthenticationRequestHandler)handler!).HandleRequestAsync();
    }

    private static OpenIdConnectOptions OidcOptions(
        string environmentName, string metadata, string? requireHttps = null, string? allow = null)
    {
        using var provider = BuildProvider(environmentName, metadata, requireHttps, allow);
        return provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
    }

    private static ServiceProvider BuildProvider(
        string environmentName, string metadata, string? requireHttps, string? allow,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDistributedMemoryCache();

        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);

        services.AddDfeSignInAuthentication(Config(metadata, requireHttps, allow), environment);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Config(string metadata, string? requireHttps, string? allow)
    {
        var values = new Dictionary<string, string?>
        {
            ["DfeSignIn:ApiClientSecret"] = "not-a-real-secret",
            ["DfeSignIn:ClientId"] = "CheckPerformanceData",
            ["DfeSignIn:Audience"] = "signin.education.gov.uk",
            ["DfeSignIn:MetadataAddress"] = metadata,
            ["DfeSignIn:ClientSecret"] = "not-a-real-secret",
        };
        if (requireHttps is not null) values[RequireHttpsMetadataKey] = requireHttps;
        if (allow is not null) values[AllowUnvalidatedTokensKey] = allow;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
