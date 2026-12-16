using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using DfE.CheckPerformanceData.Web.Models;

namespace DfE.CheckPerformanceData.Web.Controllers;

[AllowAnonymous]
public sealed class HomeController() : Controller
{
    public async Task<IActionResult> Index()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }

    // Targeted by UseStatusCodePagesWithReExecute so unmapped routes render text/html
    // via the full MVC pipeline (including the shared layout + injected session
    // comment). Without this the default 404 is text/plain and users cannot quote a
    // session id from a page they never really saw.
    //
    // A re-executed request keeps its original status code, so the request log shows a 400 as a
    // 400 and not as a 404. A direct request to this action gets 404.
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public new IActionResult NotFound()
    {
        Response.StatusCode = HttpContext.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalStatusCode
            ?? StatusCodes.Status404NotFound;

        // The rate limiter refused the request (the Contact us form). Show what to do next, and
        // none of the user's answers.
        if (Response.StatusCode == StatusCodes.Status429TooManyRequests)
            return View("TooManyRequests");

        return View();
    }
}
