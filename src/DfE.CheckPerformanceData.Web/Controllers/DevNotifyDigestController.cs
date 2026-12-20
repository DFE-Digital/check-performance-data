using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Test-only surface for the E2E suite. POST /dev/notify/digest?cadence=Daily|Weekly runs the summary
// gather for that cadence now, so a test does not wait for the daily or weekly due time. The outbox
// in the worker then sends the summary, as it does for a scheduled one.
//
// It has the same gate as DevNotifyEmailsController (DevNotifyGate): dev tools on, not Production,
// the development capture on, and no real Notify key in use. With a real key and sending on, a run
// would queue a second summary to real subscribers for a period that was already sent. The caller
// is also an administrator with the notification settings section. Each refusal is a 404.
// The POST needs an antiforgery token, so a link on another site cannot make a signed-in admin's
// browser start a summary early. A test gets one from GET /dev/antiforgery-token.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class DevNotifyDigestController(
    IConfiguration configuration,
    IHostEnvironment environment,
    IDevDigestRunner runner,
    IDevNotifyCapture capture,
    INotifyRuntime runtime) : Controller
{
    /// <summary>What the gather did, with the status as its name.</summary>
    public sealed record RunResponse(string Cadence, string Status, Guid? SendId, int Recipients, int Items);

    [HttpPost("dev/notify/digest")]
    [ValidateAntiForgeryToken]
    [RequiresNoStore]
    public async Task<IActionResult> Run(string? cadence, CancellationToken cancellationToken)
    {
        // The response names the send that the run queued, so it must not stay in a shared cache.
        Response.NoStore();

        if (!await DevNotifyGate.IsOpenAsync(configuration, environment, capture, runtime, cancellationToken))
        {
            return NotFound();
        }

        if (cadence is not (DigestCadence.Daily or DigestCadence.Weekly)) return BadRequest();

        var result = await runner.RunNowAsync(cadence, cancellationToken);
        return Json(new RunResponse(result.Cadence, result.Status.ToString(), result.SendId, result.Recipients, result.Items));
    }
}
