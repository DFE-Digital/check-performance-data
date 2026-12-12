using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Test-only surface for the E2E suite. GET /dev/notify/emails?address= returns the emails that the
// console fake was given for a reserved .test address, newest first, with their real links. The
// email log masks every token, so a test reads the live links here.
//
// The capture holds live links, so this is gated three ways: Dev:ToolsEnabled AND a hard
// production guard, like the other Dev*Controller classes; the capture itself is on (see
// DevNotifyCapture.IsAllowed); and the caller is an administrator with the notification settings
// section. Each refusal is a 404.
[RequireAdminSection(AdminNavKeys.NotificationSettings)]
public sealed class DevNotifyEmailsController(
    IConfiguration configuration,
    IHostEnvironment environment,
    IDevNotifyCapture capture) : Controller
{
    private bool IsAllowed =>
        configuration.GetValue<bool>(SettingKeys.DevToolsEnabled)
        && !environment.IsProduction()
        && capture.IsEnabled;

    [HttpGet("dev/notify/emails")]
    [RequiresNoStore]
    public async Task<IActionResult> Emails(string? address, CancellationToken cancellationToken)
    {
        // The emails carry live tokens and an address, so they must not stay in a shared cache.
        Response.NoStore();

        if (!IsAllowed) return NotFound();
        if (string.IsNullOrWhiteSpace(address)) return BadRequest();

        return Json(await capture.ReadAsync(address, cancellationToken));
    }
}
