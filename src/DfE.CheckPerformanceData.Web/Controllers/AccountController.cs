using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

public sealed class AccountController
    : Controller
{
    // Two cases come here:
    //   * Sign-in failed: the user has no organisation, or no role for this service. The OIDC
    //     sign-in is aborted (no auth cookie) before the redirect, so this allows anonymous.
    //   * A signed-in user opened an admin page that their role cannot use (#931).
    // Each case gets its own words, so the user knows what to do next.
    [AllowAnonymous]
    public IActionResult NoAccess() => User.Identity?.IsAuthenticated == true
        ? View("NoPageAccess")
        : View();

    public async Task<IActionResult> DfeSignOut()
    {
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