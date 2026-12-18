using DfE.CheckPerformanceData.Application.Audit;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Web.Impersonation;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Controllers;
using Serilog.Context;

namespace DfE.CheckPerformanceData.Web.Middleware;

public sealed class ImpersonationContextMiddleware(RequestDelegate next)
{
    public const string ReadOnlyItemKey = "CPD.Impersonation.ReadOnly";

    public async Task InvokeAsync(HttpContext context, ImpersonationSessionService session,
        IImpersonationSessionLock gate, IImpersonationAuditWriter audit, ICurrentUserService original)
    {
        var binding = session.ResolveBinding(context);
        if (binding is null) { await next(context); return; }
        // Hold through MVC session commit. Writes and transitions on another replica cannot race.
        await using var lease = new SingleReleaseLease(await gate.AcquireAsync(binding, context.RequestAborted));
        await session.InitialiseAsync(binding, context.RequestAborted);
        using var impersonationLogScope = LogContext.PushProperty("IsImpersonating", session.IsImpersonating);
        IImpersonationPreviewStore? previewStore = null;
        string? previewGeneration = null;
        if (session.IsImpersonating)
        {
            context.Items[ReadOnlyItemKey] = true;
            previewGeneration = session.State?.Generation;

            // The preview lives in the shared store, so load it once here and save it once below,
            // inside the impersonation lock. Every replica then reads the same journey state.
            if (session.PreviewStore is { } store && session.Binding is { } activeBinding
                && previewGeneration is { } activeGeneration
                && context.Features.Get<ISessionFeature>() is { } sessionFeature)
            {
                await store.LoadAsync(activeBinding, activeGeneration, context.RequestAborted);
                sessionFeature.Session = new ImpersonationPreviewSession(sessionFeature.Session, store);
                previewStore = store;
            }
        }
        if (session.IsImpersonating && !ImpersonationAccessPolicy.CanAccess(context.User))
        {
            await audit.RecordAsync(new(original.UserId, session.OrganisationLaestab,
                session.OrganisationUrn, "Exit", DateTime.UtcNow), context.RequestAborted);
            await session.SetSelectionAsync(null, context.RequestAborted);
            await context.Session.CommitAsync(context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var safeMethod = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
        var exit = action?.ControllerName == "Impersonation" && action.ActionName == "Exit";
        var signOut = action?.ControllerName == "DfeSignOut" && action.ActionName == "Index";
        var asset = action is null && safeMethod && (context.Request.Path.StartsWithSegments("/css")
            || context.Request.Path.StartsWithSegments("/js") || context.Request.Path.StartsWithSegments("/lib")
            || context.Request.Path.StartsWithSegments("/images") || context.Request.Path.StartsWithSegments("/assets")
            || context.Request.Path.StartsWithSegments("/fonts") || context.Request.Path == "/favicon.ico"
            || context.Request.Path == "/govuk-frontend.min.css" || context.Request.Path == "/govuk-frontend.min.js");
        if (session.IsImpersonating && signOut)
        {
            await RecordAsync("Exit");
            await session.SetSelectionAsync(null, context.RequestAborted);
        }

        if (session.IsImpersonating && !exit && !signOut && !asset && (action is null || !ImpersonationEndpointPolicy.CanView(action, context.Request.Method)))
        {
            // Unknown GETs can mutate too; record denied non-read actions without logging input.
            await RecordAsync("BlockedChange");
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            // Render a controlled page using the ordinary layout, never an admin layout.
            await new Microsoft.AspNetCore.Mvc.ViewResult { ViewName = "~/Views/Impersonation/ReadOnly.cshtml" }
                .ExecuteResultAsync(new Microsoft.AspNetCore.Mvc.ActionContext(context,
                    context.GetRouteData(), action ?? new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
            return;
        }

        if (session.IsImpersonating && context.GetRouteData().Values.TryGetValue("windowId", out var routeWindow)
            && Guid.TryParse(routeWindow?.ToString(), out var windowId))
        {
            var landingPage = await context.RequestServices
                .GetRequiredService<DfE.CheckPerformanceData.Application.LandingPage.ILandingPageService>()
                .GetLandingPageDataAsync(context.RequestAborted);
            if (landingPage?.OpenWindows.All(w => w.Id != windowId) != false)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                await new Microsoft.AspNetCore.Mvc.ViewResult { ViewName = "~/Views/Impersonation/Unavailable.cshtml" }
                    .ExecuteResultAsync(new Microsoft.AspNetCore.Mvc.ActionContext(context, context.GetRouteData(),
                        action ?? new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
                return;
            }
        }

        if (!safeMethod && !exit && !signOut)
        {
            string? stamp = context.Request.Headers["X-Establishment-Context"].FirstOrDefault();
            if (stamp is null && context.Request.HasFormContentType)
                stamp = (await context.Request.ReadFormAsync(context.RequestAborted))["EstablishmentContext"].FirstOrDefault();
            if (!session.ValidStamp(stamp))
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsync("The establishment context has changed. Reload the page before making changes.");
                return;
            }
            context.Items[ImpersonationSessionService.WriteAuthorisedKey] = true;
        }

        var releaseBeforeAction = safeMethod && !session.IsImpersonating
            && context.GetEndpoint()?.Metadata.GetMetadata<LongLivedReadResponseAttribute>() is not null;
        using var readOnlySession = releaseBeforeAction ? await ReleaseBeforeActionAsync(context, lease) : null;

        try { await next(context); }
        catch (ImpersonationWriteDeniedException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("The request does not belong to the original authenticated establishment, or the context has changed. Reload the page before making changes.");
        }
        if (releaseBeforeAction) return;
        // MVC's session middleware is outside this scope; commit before releasing the lock.
        // The preview saves only when this request still belongs to the generation it loaded:
        // an exit or a selection change already removed that generation on every replica.
        if (previewStore is not null && session.IsImpersonating
            && session.State?.Generation == previewGeneration)
        {
            await previewStore.SaveAsync(context.RequestAborted);
        }
        await context.Session.CommitAsync(context.RequestAborted);

        Task RecordAsync(string operation) => audit.RecordAsync(new(original.UserId,
            session.OrganisationLaestab, session.OrganisationUrn, operation, DateTime.UtcNow), context.RequestAborted);
    }

    private static async Task<IDisposable> ReleaseBeforeActionAsync(HttpContext context, IAsyncDisposable lease)
    {
        // The response stays open, so the lock must not wait for it to end.
        await context.Session.CommitAsync(context.RequestAborted);
        var feature = context.Features.GetRequiredFeature<ISessionFeature>();
        var restore = new SessionRestore(feature, feature.Session);
        feature.Session = new LongLivedReadSession(feature.Session);
        await lease.DisposeAsync();
        return restore;
    }

    private sealed class SingleReleaseLease(IAsyncDisposable inner) : IAsyncDisposable
    {
        private IAsyncDisposable? _inner = inner;

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _inner, null) is { } lease ? lease.DisposeAsync() : ValueTask.CompletedTask;
    }

    private sealed class SessionRestore(ISessionFeature feature, ISession session) : IDisposable
    {
        public void Dispose() => feature.Session = session;
    }
}
