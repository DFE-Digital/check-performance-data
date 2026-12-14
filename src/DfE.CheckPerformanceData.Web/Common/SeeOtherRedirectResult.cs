using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Common;

/// <summary>
/// Redirects with 303 See Other. After a form POST the browser then fetches the target with GET,
/// whatever the method was. MVC's own <see cref="RedirectResult"/> can only answer 302, 301, 307 or 308.
/// </summary>
public sealed class SeeOtherRedirectResult(string url) : ActionResult
{
    public string Url { get; } = url;

    public override void ExecuteResult(ActionContext context)
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.HttpContext.Response.Headers.Location = Url;
    }
}
