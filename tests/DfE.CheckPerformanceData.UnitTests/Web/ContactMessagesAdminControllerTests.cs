using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public sealed class ContactMessagesAdminControllerTests
{
    private readonly IContactMessageAdminService _service = Substitute.For<IContactMessageAdminService>();

    private ContactMessagesAdminController Sut()
    {
        var controller = new ContactMessagesAdminController(
            _service, Substitute.For<ICurrentUserService>(), NullLogger<ContactMessagesAdminController>.Instance);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    [Fact]
    public async Task Index_passes_the_filters_to_the_service_and_is_not_cached()
    {
        _service.ListAsync("sign_up", ContactMessageStatus.Failed, 2, Arg.Any<CancellationToken>())
            .Returns(new ContactMessageList { Page = 2, TotalPages = 2 });
        var controller = Sut();

        var result = await controller.Index("sign_up", ContactMessageStatus.Failed, 2);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal(2, Assert.IsType<ContactMessageList>(view.Model).Page);
        Assert.Contains("no-store", controller.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Details_of_an_unknown_message_goes_back_to_the_list()
    {
        var result = await Sut().Details(Guid.NewGuid());

        Assert.Equal(nameof(ContactMessagesAdminController.Index), Assert.IsType<RedirectToActionResult>(result).ActionName);
    }

    [Fact]
    public async Task Json_downloads_the_message_as_a_JSON_file()
    {
        var id = Guid.NewGuid();
        _service.GetJsonAsync(id, Arg.Any<CancellationToken>()).Returns("{}");

        var result = await Sut().Json(id);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/json", file.ContentType);
        Assert.Equal($"contact-message-{id}.json", file.FileDownloadName);
    }

    [Fact]
    public async Task Attachment_downloads_the_file_with_its_name_and_never_inline()
    {
        var id = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        _service.GetAttachmentAsync(id, attachmentId, Arg.Any<CancellationToken>())
            .Returns(new ContactMessageFile("results.xlsx", [1]));

        var result = await Sut().Attachment(id, attachmentId);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/octet-stream", file.ContentType);
        Assert.Equal("results.xlsx", file.FileDownloadName);
    }

    [Fact]
    public async Task Attachment_that_does_not_exist_is_not_found()
    {
        Assert.IsType<NotFoundResult>(await Sut().Attachment(Guid.NewGuid(), Guid.NewGuid()));
    }
}
