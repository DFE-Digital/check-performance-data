using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

// Tells a person, once, that their email updates were linked to their account.
//
// The sign-in callback is a cross-site form post, so the browser does not send the Lax session
// cookie with it. Writing the session there would start a new session and replace the person's
// own, losing whatever they stored before they signed in. So the callback never touches the
// session. It sets a short-lived cookie that holds the address in protected form instead. The
// first page that shows the banner reads the cookie, and the cookie is removed as that response
// starts. A request that does not show the banner leaves the cookie for the next page.
public static class SubscriberClaimNotice
{
    public const string CookieName = "cpd-claimed-email";

    // For a controller that runs in an ordinary request, where TempData is safe to use.
    public const string TempDataKey = "SubscriberClaimedEmail";

    private const string Purpose = "CPD.SubscriberClaimNotice.v1";
    private const string AddressItemKey = "CPD.SubscriberClaimNotice.Address";
    private const string TakenItemKey = "CPD.SubscriberClaimNotice.Taken";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    // Sign-in callback: no session, no TempData.
    public static void Remember(HttpContext context, ReconcileOutcome outcome, string? email)
    {
        if (!Applies(outcome, email)) return;

        var protector = context.RequestServices
            .GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(Purpose);

        context.Response.Cookies.Append(CookieName, protector.Protect(email!), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
            IsEssential = true,
            MaxAge = Lifetime
        });
    }

    // Controller: MVC saves its own TempData after the action.
    public static void Remember(ITempDataDictionary tempData, ReconcileOutcome outcome, string? email)
    {
        if (!Applies(outcome, email)) return;
        tempData[TempDataKey] = email;
    }

    // Runs early in the pipeline. Reads the cookie, and removes it once a page has shown it.
    public static Task LoadAsync(HttpContext context)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var value) || string.IsNullOrEmpty(value))
            return Task.CompletedTask;

        string? email = null;
        try
        {
            email = context.RequestServices
                .GetRequiredService<IDataProtectionProvider>()
                .CreateProtector(Purpose)
                .Unprotect(value);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // A forged or stale value shows nothing, and is removed.
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            context.Response.Cookies.Delete(CookieName);
            return Task.CompletedTask;
        }

        context.Items[AddressItemKey] = email;
        context.Response.OnStarting(() =>
        {
            if (context.Items.ContainsKey(TakenItemKey)) context.Response.Cookies.Delete(CookieName);
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    // Called by the view that shows the banner. Marks the notice as shown.
    public static string? Take(HttpContext context)
    {
        if (context.Items[AddressItemKey] is not string email) return null;
        context.Items[TakenItemKey] = true;
        return email;
    }

    // True when this request carries a notice that a page will show. Read before the page renders,
    // so the layout can keep third-party scripts off the page that shows the address.
    public static bool IsPending(HttpContext context) => context.Items[AddressItemKey] is string;

    // Sign-out: the notice must not outlive the session it belongs to.
    public static void Forget(HttpContext context) => context.Response.Cookies.Delete(CookieName);

    private static bool Applies(ReconcileOutcome outcome, string? email) =>
        outcome == ReconcileOutcome.Claimed && !string.IsNullOrWhiteSpace(email);
}

// Puts the notice cookie where the banner can read it.
public sealed class SubscriberClaimNoticeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        await SubscriberClaimNotice.LoadAsync(context);
        await next(context);
    }
}
