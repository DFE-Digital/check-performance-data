using DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

internal static class DfeSignInTokenChecks
{
    internal const string CallbackRefusalMessage = "The DfE Sign-in callback accepts an authorisation code only.";

    private const string RequireHttpsMetadataKey =
        DfeSigninSettings.SectionName + ":" + nameof(DfeSigninSettings.RequireHttpsMetadata);
    private const string AllowUnvalidatedTokensKey =
        DfeSigninSettings.SectionName + ":" + nameof(DfeSigninSettings.AllowUnvalidatedTokens);

    internal static void EnsureAllowed(DfeSigninSettings settings, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        if (!settings.RequireHttpsMetadata)
        {
            throw new InvalidOperationException(
                $"{RequireHttpsMetadataKey} can be false only in the Development environment.");
        }

        if (settings.AllowUnvalidatedTokens)
        {
            throw new InvalidOperationException(
                $"{AllowUnvalidatedTokensKey} can be true only in the Development environment.");
        }
    }

    internal static bool AreRelaxed(DfeSigninSettings settings, IHostEnvironment environment) =>
        settings.AllowUnvalidatedTokens
        && environment.IsDevelopment()
        && Uri.TryCreate(settings.MetadataAddress, UriKind.Absolute, out var metadata)
        && metadata.Scheme == Uri.UriSchemeHttp;

    internal static void Relax(OpenIdConnectOptions options)
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            ValidateIssuerSigningKey = false,
            RequireSignedTokens = false,
            SignatureValidator = (token, _) => new JsonWebToken(token),
        };
        options.ProtocolValidator.RequireNonce = false;
    }

    internal static Task RefuseTokens(MessageReceivedContext context)
    {
        var message = context.ProtocolMessage;
        if (!string.IsNullOrEmpty(message.IdToken) || !string.IsNullOrEmpty(message.AccessToken))
        {
            context.Fail(CallbackRefusalMessage);
        }

        return Task.CompletedTask;
    }
}
