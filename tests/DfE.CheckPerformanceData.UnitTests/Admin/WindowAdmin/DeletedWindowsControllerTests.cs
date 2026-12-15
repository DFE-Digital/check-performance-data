using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels.WindowAdmin;
using DfE.CheckPerformanceData.Web.Controllers.WindowAdmin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin.WindowAdmin;

public class DeletedWindowsControllerTests
{
    private static readonly Guid WindowId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly IDeletedWindowService _deletedWindows = Substitute.For<IDeletedWindowService>();

    private DeletedWindowsController Build()
    {
        var controller = new DeletedWindowsController(_deletedWindows)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.TempData = new TempDataDictionary(controller.HttpContext, Substitute.For<ITempDataProvider>());
        return controller;
    }

    [Fact]
    public async Task Index_lists_the_deleted_windows()
    {
        var deleted = new DeletedWindowDto(WindowId, "KS4 June 2026", new DateTime(2026, 6, 15, 9, 30, 0, DateTimeKind.Utc), "admin@example.com");
        _deletedWindows.ListAsync(Arg.Any<CancellationToken>()).Returns([deleted]);

        var view = Assert.IsType<ViewResult>(await Build().Index(CancellationToken.None));

        Assert.Equal(DeletedWindowsController.PageView, view.ViewName);
        Assert.Equal(deleted, Assert.Single(Assert.IsType<DeletedWindowsViewModel>(view.Model).Windows));
    }

    [Fact]
    public async Task Restore_restores_the_window_and_says_so()
    {
        _deletedWindows.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns("KS4 June 2026");
        var controller = Build();

        var result = await controller.Restore(WindowId, CancellationToken.None);

        Assert.Equal("/admin/deleted-windows", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("KS4 June 2026 restored.", controller.TempData[DeletedWindowsController.TempDataKey]);
    }

    [Fact]
    public async Task Restore_of_a_window_that_is_not_deleted_returns_not_found()
    {
        _deletedWindows.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns((string?)null);

        Assert.IsType<NotFoundResult>(await Build().Restore(WindowId, CancellationToken.None));
    }
}
