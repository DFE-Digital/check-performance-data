using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

public sealed class AccountController
    : Controller
{
    // Shown when a user authenticates with DfE Sign-in but has no organisation
    // or no role/access record for this service. Must allow anonymous because the
    // OIDC sign-in is aborted (no auth cookie) before redirecting here.
    [AllowAnonymous]
    public IActionResult NoAccess() => View();

    [AllowAnonymous]
    public IActionResult SignInAgain() => View();

    public async Task<IActionResult> DfeSignOut()
    {
        // The notice that names the person's address must not outlive their session.
        SubscriberClaimNotice.Forget(HttpContext);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme);
        return SignOut(
            new AuthenticationProperties
            {
                RedirectUri = Url.Action("Index", "Home")
            },
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme
        );
    }
}