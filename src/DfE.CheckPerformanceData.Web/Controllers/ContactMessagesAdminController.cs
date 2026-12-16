using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.Controllers;

// Read-only admin pages for the stored Contact us messages: a list, the details of one message,
// a JSON download and each attached file. Every page shows personal data, so every page is
// no-store and every view or download is logged with ids only.
[RequireAdminSection(AdminNavKeys.ContactMessages)]
[Route("admin/contact-messages")]
public sealed class ContactMessagesAdminController(
    IContactMessageAdminService service,
    ICurrentUserService currentUser,
    ILogger<ContactMessagesAdminController> logger) : Controller
{
    [HttpGet("")]
    [RequiresNoStore]
    public async Task<IActionResult> Index(
        string? queryType, ContactMessageStatus? status, int page = 1, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        ViewData["AdminActiveKey"] = AdminNavKeys.ContactMessages;
        var list = await service.ListAsync(queryType, status, page, cancellationToken);
        logger.LogInformation("Admin {UserId} opened the Contact us messages list, page {Page}", currentUser.UserId, list.Page);
        return View("~/Views/Admin/ContactMessages/Index.cshtml", list);
    }

    [HttpGet("{id:guid}")]
    [RequiresNoStore]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        ViewData["AdminActiveKey"] = AdminNavKeys.ContactMessages;
        var details = await service.GetAsync(id, cancellationToken);
        if (details is null)
            return RedirectToAction(nameof(Index));

        LogAccess("message", id);
        return View("~/Views/Admin/ContactMessages/Details.cshtml", details);
    }

    [HttpGet("{id:guid}/json")]
    [RequiresNoStore]
    public async Task<IActionResult> Json(Guid id, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var json = await service.GetJsonAsync(id, cancellationToken);
        if (json is null)
            return NotFound();

        LogAccess("JSON download", id);
        return File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", $"contact-message-{id}.json");
    }

    [HttpGet("{id:guid}/attachments/{attachmentId:guid}")]
    [RequiresNoStore]
    public async Task<IActionResult> Attachment(Guid id, Guid attachmentId, CancellationToken cancellationToken = default)
    {
        Response.NoStore();
        var file = await service.GetAttachmentAsync(id, attachmentId, cancellationToken);
        if (file is null)
            return NotFound();

        LogAccess("attachment", id);
        // octet-stream and a download name: the browser saves the file and does not open it.
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    // Ids only: the message holds personal data, so the log names the admin and the message.
    private void LogAccess(string what, Guid id) =>
        logger.LogInformation("Admin {UserId} opened the {What} of Contact us message {MessageId}", currentUser.UserId, what, id);
}
