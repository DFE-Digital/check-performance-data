using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Infrastructure.ContactForm;
using Dfe.Analytics;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.ClaimsEnrichment;
using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Infrastructure.Analytics;
using DfE.CheckPerformanceData.Application.DfESignInApiClient;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.ResultsEnquiry;
using DfE.CheckPerformanceData.Application.RulesConfig;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.DfeSignInApiClient;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.Resilience;
using DfE.CheckPerformanceData.Infrastructure.RulesEngine;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Notify.Client;
using Notify.Interfaces;
using Refit;
using DfE.CheckPerformanceData.Infrastructure.Notify;

using DfE.CheckPerformanceData.Infrastructure.Authentication;

namespace DfE.CheckPerformanceData.Infrastructure;

public static class DependencyManager
{
    private const string SignInAgainPath = "/Account/SignInAgain";

    public static IServiceCollection AddInfrastructureDependencies(this IServiceCollection services, IConfiguration config)
    {
        var conn = config.GetConnectionString("AzureStorage");
        if (!string.IsNullOrEmpty(conn))
        {
            services.AddSingleton<BlobServiceClient>(new BlobServiceClient(conn));
        }

        //services.Configure<NotifySettings>(config.GetSection(NotifySettings.SectionName));
        //// GOV.UK Notify is delivered under a separate ticket; until then a no-op keeps the
        //// dead-letter alerting pipeline wired without taking a dependency on the Notify SDK.
        //services.AddSingleton<INotifyService, NotifyService>();

        // Pupil data lives in per-school JSON blobs. Registered here (rather than only in
        // the Web host) because the Persistence repositories that consume it are pulled in
        // by every host that calls AddPersistenceDependencies — including the worker.
        services.AddScoped<IPupilDataBlobClient, PupilDataBlobClient>();
        // ICheckingDataReader takes only a BlobServiceClient, so it is safe to construct in every
        // host that reaches this bundle (including the worker). ICheckingExerciseIngress is
        // deliberately NOT registered here: it also needs ICheckingExerciseDefinitionRepository
        // (Persistence, wired by AddPersistenceDependencies — which the worker opts out of, see
        // the IResultsClient note below) and ICsvSchemaFileProcessor (registered only in
        // the Web host's AddCpdBlobStorage). Registering it here would pass validate-on-build for
        // no host, because the web host never calls AddInfrastructureDependencies either — see
        // BlobStorageExtensions.AddCpdBlobStorage, which is where it is registered instead.
        services.AddScoped<ICheckingDataReader, CheckingDataReader>();

        // IResultsClient is deliberately NOT registered here. Its implementation takes an
        // IMemoryCache, which this bundle's only caller — the worker — does not have: AddMemoryCache
        // comes from AddPersistenceDependencies, and the worker opts out of that so its manual
        // DbContext registration stays the single source of truth. Registering it here therefore
        // failed validate-on-build and took the whole worker process down, consumers and retention
        // jobs included, over a service the worker never resolves. Every consumer is in the web
        // host, which assembles its own blob clients in AddCpdBlobStorage and registers it there.

        // Analytics sink: the real dfe-analytics adapter when DfeAnalytics:DatasetId is
        // configured (deployed envs wire it via Terraform), else a no-op so dev/review/
        // tests boot without GCP. AddDfeAnalytics binds the DfeAnalytics:* section and
        // registers IEventSender; its BigQueryClient is built lazily (WIF or cred JSON)
        // and only dereferenced when an event is actually sent.
        if (!string.IsNullOrEmpty(config.GetSection("DfeAnalytics")["DatasetId"]))
        {
            services.AddDfeAnalytics();
            services.AddTransient<IAnalyticsService, DfeAnalyticsService>();
        }
        else
        {
            services.TryAddSingleton<IAnalyticsService, NullAnalyticsService>();
        }

        return services;
    }

    /// <summary>
    /// Registers <see cref="BlobRulesProvider"/> as both <see cref="IRulesProvider"/>
    /// and an <see cref="IHostedService"/> so it loads the rules JSON before the
    /// queue worker starts dequeuing messages. Also wires
    /// <see cref="RulesProviderHealthCheck"/> into the host's health-check pipeline.
    /// </summary>
    public static IServiceCollection AddRulesProvider(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<BlobRulesProviderOptions>(config.GetSection(BlobRulesProviderOptions.SectionName));

        services.AddSingleton<IRulesBlobReader>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<BlobRulesProviderOptions>>().Value;
            var connection = config.GetConnectionString("AzureStorage")
                ?? throw new InvalidOperationException(
                    "AzureStorage connection string is required for the rules provider.");
            var container = new BlobServiceClient(connection).GetBlobContainerClient(options.RulesBlobContainer);
            return new AzureRulesBlobReader(container);
        });

        // The same clock as the web host (#535). The worker reads no exercise dates today; this
        // keeps it that way safely if one moves here.
        services.AddSingleton<TimeProvider>(UkTimeProvider.Instance);

        // Self-seed the rules-config blobs from the image-bundled JSON when absent. Registered as a
        // hosted service *before* the provider below so it runs first and the provider's initial
        // synchronous load sees freshly-seeded rules (reporting Healthy instead of cold-fallback on a
        // fresh environment). Version-gated: a stored blob is replaced only when the bundled seed's
        // version is newer, or when the stored blob is not valid.
        services.TryAddSingleton<IRulesConfigStore, BlobRulesConfigStore>();
        services.AddHostedService<RulesConfigSeeder>();

        services.AddSingleton<BlobRulesProvider>();
        services.AddSingleton<IRulesProvider>(sp => sp.GetRequiredService<BlobRulesProvider>());
        services.AddHostedService(sp => sp.GetRequiredService<BlobRulesProvider>());
        
        services.AddHealthChecks()
            .AddCheck<RulesProviderHealthCheck>("rules-provider");

        return services;
    }

    public static IServiceCollection AddDfeSignInAuthentication(
        this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        var settings = config.GetSection(DfeSigninSettings.SectionName).Get<DfeSigninSettings>()
            ?? throw new InvalidOperationException(
                $"Configuration section '{DfeSigninSettings.SectionName}' is missing or empty. " +
                "Set DfeSignIn:MetadataAddress, DfeSignIn:ClientId, DfeSignIn:ClientSecret, " +
                "DfeSignIn:Audience and DfeSignIn:ApiClientSecret in appsettings.json " +
                "or via environment variables (e.g. DfeSignIn__MetadataAddress).");
        Validator.ValidateObject(settings, new ValidationContext(settings), validateAllProperties: true);
        DfeSignInTokenChecks.EnsureAllowed(settings, environment);
        var tokenChecksRelaxed = DfeSignInTokenChecks.AreRelaxed(settings, environment);
        var idleTimeout = TimeSpan.FromMinutes(settings.IdleTimeoutMinutes);
        var renewalInterval = TimeSpan.FromMinutes(settings.RenewalIntervalMinutes);
        var signInAgeTolerance = TimeSpan.FromMinutes(settings.SignInAgeToleranceMinutes);
        var requireAuthTime = settings.RequireAuthTime;

        // The auth cookie leaves the pod, so outside Development it must carry Secure. Development
        // keeps SameAsRequest because the local stack runs over plain HTTP and a forced-Secure
        // cookie would never be stored by the browser. Being HTTPS on a deployed pod depends on
        // trusting the ingress's X-Forwarded-Proto, which AddCpdCoreWeb now does.
        var securePolicy = environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;

        // The ticket is held server-side and the cookie carries only a key — see
        // DistributedCacheTicketStore for why the cookie's size is an availability concern.
        services.AddCpdAuthenticationTicketStore(
            store => store.SingleSessionPerUser = settings.SingleSessionPerUser);

        services.AddAuthentication(options =>
        {
            options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        })
            .AddCookie(o =>
            {
                o.ExpireTimeSpan = idleTimeout;
                o.SlidingExpiration = true;
                o.Events.OnCheckSlidingExpiration = ctx =>
                {
                    ctx.ShouldRenew |= ctx.ElapsedTime >= renewalInterval;
                    return Task.CompletedTask;
                };
                o.Cookie.SecurePolicy = securePolicy;
                // o.LogoutPath = "/auth/logout";
                //
                // o.Events.OnRedirectToAccessDenied = ctx =>
                // {
                //     ctx.Response.StatusCode = 403;
                //     ctx.Response.Redirect("/user-with-no-role");
                //     return Task.CompletedTask;
                // };
            })
            .AddOpenIdConnect(options =>
            {
                options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.MetadataAddress = settings.MetadataAddress;
                options.ClientId = settings.ClientId;
                options.ClientSecret = settings.ClientSecret;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.SaveTokens = true;
                options.CallbackPath = "/auth/callback";
                options.SignedOutCallbackPath = "/auth/signout-callback";
                // Not prompt=login: it makes a user who has just signed in at DfE Sign-in sign in twice.
                options.MaxAge = idleTimeout;

                // These already default to Always on the framework options, but the correlation
                // and nonce cookies are SameSite=None, which browsers reject unless Secure is
                // also set — so the default is load-bearing, not incidental. Pin it explicitly
                // so a future edit or framework change cannot silently downgrade it to
                // SameAsRequest (which would drop the cookie on the callback over plain http and
                // end sign-in on the NoAccess page).
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;

                options.Scope.Clear();
                options.Scope.Add("email");
                options.Scope.Add("sub");
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("organisationid");

                if (tokenChecksRelaxed)
                {
                    DfeSignInTokenChecks.Relax(options);
                }

                options.Events.OnMessageReceived = DfeSignInTokenChecks.RefuseTokens;

                // A POST challenged after the sign-in expired would otherwise come back to its own
                // POST-only URL as a GET and land on "Page not found" — see PostChallengeReturnUrl.
                // Only the handler's default return address is replaced (the challenged URL); a
                // challenge that chose its own RedirectUri keeps it. The event runs before the
                // handler protects the properties into the state parameter, so the change carries.
                options.Events.OnRedirectToIdentityProvider = ctx =>
                {
                    var request = ctx.HttpContext.Request;
                    var challengedUrl = request.PathBase + request.Path + request.QueryString;
                    if (ctx.Properties.RedirectUri == challengedUrl
                        && PostChallengeReturnUrl.For(request) is { } returnUrl)
                    {
                        ctx.Properties.RedirectUri = returnUrl;
                    }
                    return Task.CompletedTask;
                };

                options.Events.OnTokenResponseReceived = ctx
                    => Task.CompletedTask;

                options.Events.OnUserInformationReceived = ctx
                    => Task.CompletedTask;

                options.Events.OnTokenValidated = async ctx =>
                {
                    var now = (ctx.Options.TimeProvider ?? TimeProvider.System).GetUtcNow();
                    var signInAge = SignInAge.Check(ctx.SecurityToken, idleTimeout, signInAgeTolerance, now);
                    if (SignInAge.IsRefused(signInAge.Result, requireAuthTime))
                    {
                        LogRefusedSignIn(
                            ctx.HttpContext.RequestServices
                                .GetRequiredService<ILoggerFactory>()
                                .CreateLogger("DfeSignIn"),
                            signInAge);
                        ctx.HandleResponse();
                        ctx.Response.Redirect(SignInAgainPath);
                        return;
                    }

                    if (signInAge.Result == SignInAgeResult.NoUsableAuthTime)
                    {
                        LogAcceptedWithoutAuthTime(
                            ctx.HttpContext.RequestServices
                                .GetRequiredService<ILoggerFactory>()
                                .CreateLogger("DfeSignIn"));
                    }

                    var enrichmentService = ctx.HttpContext.RequestServices
                        .GetRequiredService<IClaimsEnrichmentService>();

                    var rolesIdentity = await enrichmentService.EnrichAsync(ctx.Principal!);
                    if (rolesIdentity == null)
                    {
                        // The user authenticated but has no organisation or no role/access
                        // for this service. Abort the sign-in (no auth cookie is issued) and
                        // send them to a friendly page rather than letting them into the app
                        // with no permissions.
                        ctx.HttpContext.RequestServices
                            .GetRequiredService<ILoggerFactory>()
                            .CreateLogger("DfeSignIn")
                            .LogInformation("DfE Sign-in user has no usable organisation or role; redirecting to no-access page.");
                        ctx.HandleResponse();
                        ctx.Response.Redirect("/Account/NoAccess");
                        return;
                    }

                    ctx.Principal!.AddIdentity(rolesIdentity);

                    // Engagement metrics: record the successful sign-in. Metrics must never block sign-in,
                    // so any failure here is logged and swallowed.
                    try
                    {
                        var loginRecorder = ctx.HttpContext.RequestServices
                            .GetRequiredService<IOrganisationLoginRecorder>();
                        var loginUserId = ctx.Principal!.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
                        await loginRecorder.RecordLoginAsync(loginUserId, rolesIdentity);
                    }
                    catch (Exception ex)
                    {
                        ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                            .CreateLogger("DfeSignInEvents")
                            .LogWarning(ex, "Failed to record organisation login for dashboard metrics.");
                    }

                    // Fold together the two identities one person can have — a DfE Sign-in subject
                    // and an address they typed into an open mailing-list form — so they do not end
                    // up receiving two of everything. Creates nothing for the great majority who
                    // have never subscribed to anything. Like the metrics above, a failure here must
                    // never block a sign-in.
                    try
                    {
                        var email = ctx.Principal!.FindFirst(ClaimTypes.Email)?.Value;
                        var subject = ctx.Principal!.FindFirst(ClaimTypes.NameIdentifier)?.Value;

                        if (!string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(subject))
                        {
                            var reconciler = ctx.HttpContext.RequestServices
                                .GetRequiredService<ISubscriberReconciler>();

                            var reconcileOutcome = await reconciler.ReconcileAsync(new SubscriberIdentity
                            {
                                UserSub = subject,
                                Email = email,
                                DisplayName = rolesIdentity.FindFirst(ClaimTypes.Name)?.Value,
                                OrganisationName = rolesIdentity.FindFirst("organisation_name")?.Value,
                                Ukprn = rolesIdentity.FindFirst("ukprn")?.Value,
                                OrganisationUrn = rolesIdentity.FindFirst("organisation_urn")?.Value,
                                OrganisationLaestab = rolesIdentity.FindFirst("organisation_laestab")?.Value,
                                OrganisationTypeId = rolesIdentity.FindFirst("organisation_type_id")?.Value
                            });

                            // Tell the person, once, on the page they land on. Failing to store the
                            // notice must not block the sign-in (the surrounding catch logs it).
                            SubscriberClaimNotice.Remember(ctx.HttpContext, reconcileOutcome, email);
                        }
                    }
                    catch (Exception ex)
                    {
                        ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                            .CreateLogger("DfeSignInEvents")
                            .LogWarning(ex, "Failed to reconcile notification subscriber identities.");
                    }

                    // Clear any prior dev-impersonation marker on a fresh real sign-in so
                    // the user's effective role reflects their true DfE claims, not a
                    // stale overlay from before. The impersonation header link can be
                    // clicked again any time after sign-in to re-impersonate.
                    ctx.HttpContext.Response.Cookies.Delete("cypd-dev-impersonation");
                };

                // Safety net: any exception thrown during the remote handshake (including
                // from claims enrichment) lands here. Without this the user sees a raw 500.
                options.Events.OnRemoteFailure = ctx =>
                {
                    ctx.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("DfeSignIn")
                        .LogError(ctx.Failure, "DfE Sign-in remote authentication failed.");
                    ctx.HandleResponse();
                    ctx.Response.Redirect("/Account/NoAccess");
                    return Task.CompletedTask;
                };
            });

        return services;
    }

    private static void LogRefusedSignIn(ILogger logger, SignInAgeCheck signInAge)
    {
        if (signInAge.Age is { } age)
        {
            logger.LogWarning(
                "Refused a DfE Sign-in ({Reason}): the sign-in is {AgeMinutes} minutes old; redirecting to the sign-in-again page.",
                signInAge.Result,
                (long)age.TotalMinutes);
            return;
        }

        logger.LogWarning(
            "Refused a DfE Sign-in ({Reason}): the ID token has no usable auth_time claim; redirecting to the sign-in-again page.",
            signInAge.Result);
    }

    private static void LogAcceptedWithoutAuthTime(ILogger logger) =>
        logger.LogInformation(
            "Accepted an ID token with no usable auth_time claim, because DfeSignIn:RequireAuthTime is false.");

    public static IServiceCollection AddDfeApiClient(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<DfeSigninSettings>(config.GetSection(DfeSigninSettings.SectionName));

        services.AddHttpClient<IDfESignInApiClient, DfeSignInApiClient.DfeSignInApiClient>((serviceProvider, client) =>
        {
            var settings = serviceProvider.GetRequiredService<IOptions<DfeSigninSettings>>().Value;

            var tokenHandler = new JwtSecurityTokenHandler();
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.ApiClientSecret));
            var descriptor = new SecurityTokenDescriptor()
            {
                Issuer = settings.ClientId,
                Audience = settings.Audience,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256Signature)
            };

            var token = tokenHandler.CreateEncodedJwt(descriptor);

            client.BaseAddress = new Uri(settings.BaseUrl);
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        });

        return services;
    }

    /// <summary>
    /// Registers the Contact us ticket sending, for the web app and the worker. With
    /// <c>Zendesk:UseFake</c> true (the default when it is not set) tickets go to the dev outbox
    /// table. Otherwise they go to the real Zendesk, and the Zendesk settings must be complete.
    /// </summary>
    public static IServiceCollection AddContactTicketSending(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<ContactFormSettings>(config.GetSection(ContactFormSettings.SectionName));
        services.AddScoped<IContactTicketBuilder, ContactTicketBuilder>();
        services.AddScoped<IContactAttachmentStore, ContactAttachmentBlobStore>();
        services.AddScoped<IContactMessageStore, Persistence.ContactForm.ContactMessageStore>();
        services.AddScoped<IContactSubmissionService, ContactSubmissionService>();

        if (config.GetValue(ZendeskUseFakeKey, defaultValue: true))
        {
            services.AddScoped<IContactTicketGateway, DevOutboxContactTicketGateway>();
        }
        else
        {
            services.AddZendeskApiClient(config, requireRealClient: true);
            services.AddScoped<IContactTicketGateway, ZendeskContactTicketGateway>();
        }

        return services;
    }

    // Links from admin pages to tickets. It needs only the host settings, so it does not need
    // the API client or its credentials.
    public static IServiceCollection AddZendeskTicketLinks(this IServiceCollection services)
    {
        services.AddSingleton<IZendeskTicketLinks, ZendeskTicketLinks>();
        return services;
    }

    // Host used when the settings are incomplete and the real client is not the one that will
    // be used. .invalid is reserved by RFC 2606 and can never resolve, so a call that somehow
    // reached it fails immediately and obviously rather than reaching a real host.
    private const string UnconfiguredZendeskHost = "https://zendesk.invalid";

    // Named in the error rather than referenced from Application, which Infrastructure does not
    // depend on. Kept in step with SettingKeys.ZendeskUseFake. Both spellings are quoted because
    // the failure realistically happens in a container or a deployment slot, where configuration
    // arrives as environment variables and the colon form does nothing.
    private const string ZendeskUseFakeKey = "Zendesk:UseFake";
    private const string ZendeskUseFakeEnvironmentKey = "Zendesk__UseFake";

    // Named placeholders that carry no bracket to give themselves away. The bracketed forms are
    // matched by shape instead — see IsUnset.
    private static readonly string[] NamedZendeskPlaceholders = ["the subdomain", "the domain"];

    // A value still wearing its own instructions is not configuration: "<zendesk-api-token>" from
    // .env.example, "[PLACE THESE IN YOUR USER SECRETS]" from a user-secrets file nobody filled
    // in. None of them is blank, so a blank check waves them through and an environment with the
    // real client selected starts against whatever they happen to name. They mean "unset".
    private static bool IsUnset(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;

        var trimmed = value.Trim();
        return (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            || (trimmed.StartsWith('<') && trimmed.EndsWith('>'))
            || NamedZendeskPlaceholders.Contains(trimmed, StringComparer.OrdinalIgnoreCase);
    }

    // Subdomain and Domain are structural: they are interpolated into the base address, so
    // without them there is no URI and therefore no client to construct.
    internal static List<string> MissingZendeskHostSettings(ZendeskSettings settings)
    {
        var missing = new List<string>();
        if (IsUnset(settings.Subdomain)) missing.Add(nameof(settings.Subdomain));
        if (IsUnset(settings.Domain)) missing.Add(nameof(settings.Domain));
        return missing;
    }

    // Email and ApiToken are credentials: they produce a Basic header Zendesk rejects, which
    // fails the Zendesk call and nothing else. Refusing to start over them would take the queue
    // consumers and every retention job in this process down with them — one unset variable
    // disabling all of them, over an integration none of them uses.
    internal static List<string> MissingZendeskCredentials(ZendeskSettings settings)
    {
        var missing = new List<string>();
        if (IsUnset(settings.ClientSecret)) missing.Add(nameof(settings.ClientSecret));
        if (IsUnset(settings.ClientId)) missing.Add(nameof(settings.ClientId));
        return missing;
    }

    // Both halves decide this, for different reasons: without Subdomain and Domain there is no
    // address to build, and without credentials there is nothing the address could usefully be
    // asked for. Either way the client is pointed somewhere that cannot resolve. That matters
    // beyond tidiness, because selecting the fake replaces IZendeskService and nothing else —
    // IZendeskAttachmentService stays the real Refit client, and an unresolvable address is what
    // keeps a half-configured environment from reaching a real Zendesk through it.
    internal static Uri ZendeskBaseAddress(ZendeskSettings settings) =>
        MissingZendeskHostSettings(settings).Count == 0
        && MissingZendeskCredentials(settings).Count == 0
            ? new Uri($"https://{settings.Subdomain.Trim()}.{settings.Domain.Trim()}.com")
            : new Uri(UnconfiguredZendeskHost);

    /// <param name="requireRealClient">
    /// Whether the real Zendesk client is the one that will actually be used. When false — the
    /// fake service is selected, which is the default for a fresh dev or test environment —
    /// incomplete settings are tolerated in silence and the client is pointed at an unresolvable
    /// host, because nothing will call it. When true they are a misconfiguration, and how loudly
    /// depends on which: a missing hostname setting leaves no client to build and stops
    /// registration; a missing credential costs only the Zendesk call and is warned about at
    /// start.
    /// </param>
    public static IServiceCollection AddZendeskApiClient(
        this IServiceCollection services, IConfiguration config, bool requireRealClient = true)
    {
        // More than one feature needs the client (the egress, the Contact us form, the worker).
        // The first call registers it. A second call changes nothing.
        if (services.Any(d => d.ServiceType == typeof(IZendeskApi)))
            return services;

        services.AddTransient<RefitLoggingHandler>();
        

        var settings = config.GetSection(ZendeskSettings.SectionName).Get<ZendeskSettings>();

        if (settings == null)
        {
            throw new InvalidOperationException("ZendeskSettings section is missing in the configuration.");
        }

        // The base address is built by interpolating Subdomain and Domain, so unset values
        // produce "https://..com" — not a parseable hostname. Left unchecked that surfaces as a
        // UriFormatException thrown while the host resolves its hosted services, which kills the
        // process before anything starts and says nothing about which setting is missing. An
        // unset variable in a compose file or a deployment slot is the likeliest way to get
        // here, so it is worth naming the culprits.
        var missingHostSettings = MissingZendeskHostSettings(settings);
        if (missingHostSettings.Count > 0 && requireRealClient)
        {
            throw new InvalidOperationException(
                $"ZendeskSettings is incomplete: {string.Join(", ", missingHostSettings)} " +
                $"{(missingHostSettings.Count == 1 ? "is" : "are")} not set. Set the corresponding " +
                $"ZendeskSettings__* configuration values, or set {ZendeskUseFakeKey}=true " +
                $"({ZendeskUseFakeEnvironmentKey} as an environment variable) to run against the " +
                "fake Zendesk service instead.");
        }

        // A missing credential is worth saying out loud and not worth stopping for, so it is
        // reported at start instead. Registration runs before the host exists and so before
        // there is any logger to write to, which is why this has to wait for a hosted service.
        var missingCredentials = MissingZendeskCredentials(settings);
        if (missingCredentials.Count > 0 && requireRealClient)
        {
            services.AddHostedService(sp => new ZendeskCredentialWarning(
                missingCredentials,
                sp.GetRequiredService<ILogger<ZendeskCredentialWarning>>()));
        }

        services.Configure<ZendeskSettings>(config.GetSection(ZendeskSettings.SectionName));

        // Register the OAuth token provider (singleton - caches token and refreshes automatically)
        services.AddSingleton<IOAuthTokenProvider, OAuthTokenProvider>();
        services.AddTransient<DfE.CheckPerformanceData.Infrastructure.ZendeskClient.ZendeskOAuthHandler>();


        services.AddRefitGeneratedClient<IZendeskApi>(new RefitSettings
        {
            ContentSerializer = new NewtonsoftJsonContentSerializer()
        })
           .ConfigureHttpClient(c =>
           {
               c.BaseAddress = ZendeskBaseAddress(settings);
               c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
           })
           .AddHttpMessageHandler<RefitLoggingHandler>()
           .AddHttpMessageHandler<ZendeskOAuthHandler>();

        services.AddScoped<IZendeskService, ZendeskService>();
        services.AddScoped<IZendeskAttachmentService, ZendeskAttachmentService>();

        // Register ZendeskTicketFieldSettings and IZendeskTicketFieldService
        services.Configure<ZendeskTicketFieldSettings>(config.GetSection(ZendeskTicketFieldSettings.SectionName));
        services.AddSingleton<ZendeskTicketFieldSettings>(
            sp => sp.GetRequiredService<IOptions<ZendeskTicketFieldSettings>>().Value);
        services.AddSingleton<IZendeskTicketFieldService, ZendeskTicketFieldService>();

        // A field ID that is not set causes no error: the worker leaves the field out of each
        // ticket. Say so at start, so that a local worker with an old settings file is noticed.
        var ticketFieldSettings = config.GetSection(ZendeskTicketFieldSettings.SectionName).Get<ZendeskTicketFieldSettings>()
            ?? new ZendeskTicketFieldSettings();
        var unsetFieldIds = ticketFieldSettings.UnsetFieldIdNames()
            .Select(name => $"{ZendeskTicketFieldSettings.SectionName}__{name}")
            .ToList();
        if (unsetFieldIds.Count > 0 && requireRealClient)
        {
            services.AddHostedService(sp => new ZendeskTicketFieldWarning(
                unsetFieldIds,
                sp.GetRequiredService<ILogger<ZendeskTicketFieldWarning>>()));
        }

        services.AddOptions<PollySettings>()
            .Bind(config.GetSection(PollySettings.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Same reasoning as the client settings above: this names a view that exists in a real
        // Zendesk instance, so it is only required when a real Zendesk is the one being talked
        // to. Validated on start, so demanding it regardless is another way for one unset
        // variable to stop the worker — and with it the queue consumers and every retention job
        // — over an integration none of them is using.
        var checkingExercise = services.AddOptions<SchoolCheckingExerciseSettings>()
            .Bind(config.GetSection(SchoolCheckingExerciseSettings.SectionName));
        if (requireRealClient)
        {
            checkingExercise
                .Validate(s => !string.IsNullOrEmpty(s.TargetViewTitle), "TargetViewTitle is required")
                .ValidateOnStart();
        }

        return services;
    }

    public static IServiceCollection AddNotifyService(this IServiceCollection services, IConfiguration config)
    {
        // No [Required], no ValidateDataAnnotations, no ValidateOnStart on this binding: missing
        // or malformed Notify configuration is a banner in the admin area (see NotifyModeResolver),
        // never a reason either host refuses to start. The one exception is
        // the journey path below, which still validates its own configured template id — but only
        // when the real client is the one that will actually be used.
        services.AddOptions<NotifySettings>()
            .Bind(config.GetSection(NotifySettings.SectionName));

        // The runtime resolver's own dependencies. INotifyEmailClient is deliberately NOT
        // registered here at all: the module's mail (direct sends, the outbox) resolves a channel
        // per call from INotifyRuntime instead, so anything that still asks for a static
        // INotifyEmailClient fails ValidateOnBuild rather than quietly getting the wrong client.
        services.AddSingleton<INotifyClientFactory, DfE.CheckPerformanceData.Infrastructure.Notify.NotifyClientFactory>();
        services.AddSingleton<DfE.CheckPerformanceData.Infrastructure.Notify.NotifyClientCache>();
        services.AddSingleton(new DfE.CheckPerformanceData.Infrastructure.Notify.NotifyUseFakeSetting(
            NotifyServiceRegistration.ShouldUseFake(config)));
        services.AddScoped<INotifyRuntime, DfE.CheckPerformanceData.Infrastructure.Notify.NotifyRuntime>();
        services.AddDevNotifyCapture(config);

        services.AddScoped<INotificationMailer, DfE.CheckPerformanceData.Infrastructure.Notify.NotificationMailer>();

        AddJourneyNotifyService(services, config);

        return services;
    }

    /// <summary>
    /// The development capture of the console fake's emails. It is on only where
    /// <see cref="DfE.CheckPerformanceData.Infrastructure.Notify.DevNotifyCapture.IsAllowed"/> is
    /// true and the host registers a shared distributed cache. Anything else gets the disabled
    /// capture, so a host that cannot decide keeps nothing.
    /// </summary>
    public static IServiceCollection AddDevNotifyCapture(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<DfE.CheckPerformanceData.Infrastructure.Notify.IDevNotifyCapture>(sp =>
        {
            // Decide first: building the PostgreSQL cache opens a connection, so a host with the
            // capture off never builds it.
            if (!DfE.CheckPerformanceData.Infrastructure.Notify.DevNotifyCapture.IsAllowed(
                    config, sp.GetService<IHostEnvironment>()))
            {
                return DfE.CheckPerformanceData.Infrastructure.Notify.DevNotifyCapture.Disabled;
            }

            var cache = sp.GetService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>();
            return cache is not null
                ? new DfE.CheckPerformanceData.Infrastructure.Notify.DevNotifyCapture(
                    cache, sp.GetService<TimeProvider>() ?? TimeProvider.System)
                : DfE.CheckPerformanceData.Infrastructure.Notify.DevNotifyCapture.Disabled;
        });
        return services;
    }

    // The six journey emails and the DLQ alert (INotifyService) belong to the Notify service this
    // deployment's own configuration was issued for — an admin-entered key from a possibly
    // different service must never be used for them, so they keep their own client built straight
    // from configuration, independent of INotifyRuntime and the admin settings row entirely.
    private static void AddJourneyNotifyService(IServiceCollection services, IConfiguration config)
    {
        var useFakeConfigured = NotifyServiceRegistration.ShouldUseFake(config);
        var configuredKey = config[$"{NotifySettings.SectionName}:ApiKey"];
        var journeyIsReal = !useFakeConfigured && NotifyApiKeyFormat.IsValid(configuredKey);

        // In Production a missing or malformed key would send submission confirmations and the
        // dead-letter alert to the console, with a warning nobody reads. Stop the host instead.
        // The message never includes the configured value.
        if (!journeyIsReal && NotifyServiceRegistration.IsProduction(config))
        {
            throw new InvalidOperationException(
                $"{NotifySettings.SectionName}:ApiKey is missing or is not a GOV.UK Notify API key. " +
                "Production needs it for the journey emails. Set it in the environment's secrets.");
        }

        if (!journeyIsReal)
        {
            // The same NotifyService as the real path, over the console client and told it is
            // mocked, so journey emails still reach the email log (as not sent, and why) with
            // everything a resend needs.
            var mode = useFakeConfigured
                ? DfE.CheckPerformanceData.Infrastructure.Notify.JourneyNotifyMode.UseFakeIsOn
                : DfE.CheckPerformanceData.Infrastructure.Notify.JourneyNotifyMode.NoUsableKey;
            services.AddSingleton<INotifyService>(sp => new NotifyService(
                new DfE.CheckPerformanceData.Infrastructure.Notify.DevConsoleNotifyEmailClient(
                    sp.GetRequiredService<ILogger<DfE.CheckPerformanceData.Infrastructure.Notify.DevConsoleNotifyEmailClient>>()),
                sp.GetRequiredService<IOptions<NotifySettings>>(),
                sp.GetRequiredService<ILogger<NotifyService>>(),
                sp.GetRequiredService<IEmailLog>(),
                resiliencePipeline: null,
                mode));
            services.AddHostedService(sp => new DfE.CheckPerformanceData.Infrastructure.Notify.NotifyJourneyFallbackWarning(
                useFakeConfigured, sp.GetRequiredService<ILogger<DfE.CheckPerformanceData.Infrastructure.Notify.NotifyJourneyFallbackWarning>>()));
            return;
        }

        services.AddOptions<PollySettings>()
            .Bind(config.GetSection("NotifyPollySettings"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IAsyncNotificationClient>(_ => new NotificationClient(configuredKey));
        services.AddSingleton<DfE.CheckPerformanceData.Infrastructure.Notify.NotifyEmailClient>(sp =>
            new DfE.CheckPerformanceData.Infrastructure.Notify.NotifyEmailClient(sp.GetRequiredService<IAsyncNotificationClient>()));

        services.AddSingleton<ResiliencePipeline>(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<PollySettings>>().Value;
            var logger = sp.GetRequiredService<ILogger<NotifyService>>();
            return ResiliencePipelineFactory.CreateNotifyRetryPipeline(settings, logger);
        });

        services.AddSingleton<INotifyService>(sp => new NotifyService(
            sp.GetRequiredService<DfE.CheckPerformanceData.Infrastructure.Notify.NotifyEmailClient>(),
            sp.GetRequiredService<IOptions<NotifySettings>>(),
            sp.GetRequiredService<ILogger<NotifyService>>(),
            sp.GetRequiredService<IEmailLog>(),
            sp.GetRequiredService<ResiliencePipeline>(),
            DfE.CheckPerformanceData.Infrastructure.Notify.JourneyNotifyMode.Real));
    }
}