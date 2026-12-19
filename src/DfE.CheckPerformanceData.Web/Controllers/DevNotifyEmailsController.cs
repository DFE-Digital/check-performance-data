using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Test-only surface for the E2E suite. GET /dev/notify/emails?address= returns the emails that the
// console fake was given for a reserved .test address, newest first, with their real links. The
// email log masks every token, so a test reads the live links here.
//
// The capture holds live links. The endpoint has the same gate as DevNotifyDigestController
// (DevNotifyGate): dev tools on, not Production, the capture on (see DevNotifyCapture.IsAllowed),
// and no real Notify key in use, including one typed in the admin area. The caller is also an
// administrator with the notification settings section. Each refusal is a 404. A test reads this endpoint before it turns sending on, so a host that could really
// send refuses the test before it emails anyone.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class DevNotifyEmailsController(
    IConfiguration configuration,
    IHostEnvironment environment,
    IDevNotifyCapture capture,
    INotifyRuntime runtime) : Controller
{
    [HttpGet("dev/notify/emails")]
    [RequiresNoStore]
    public async Task<IActionResult> Emails(string? address, CancellationToken cancellationToken)
    {
        // The emails carry live tokens and an address, so they must not stay in a shared cache.
        Response.NoStore();

        if (!await DevNotifyGate.IsOpenAsync(configuration, environment, capture, runtime, cancellationToken))
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(address)) return BadRequest();

        return Json(await capture.ReadAsync(address, cancellationToken));
    }
}
