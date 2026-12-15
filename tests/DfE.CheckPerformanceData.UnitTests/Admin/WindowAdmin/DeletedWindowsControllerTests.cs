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
        _deletedWindows.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns(new RestoredWindow("KS4 June 2026", false));
        var controller = Build();

        var result = await controller.Restore(WindowId, CancellationToken.None);

        Assert.Equal("/admin/deleted-windows", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("KS4 June 2026 restored.", controller.TempData[DeletedWindowsController.TempDataKey]);
    }

    [Fact]
    public async Task Restore_of_a_window_with_an_ended_exercise_tells_the_admin_to_check_its_requests()
    {
        _deletedWindows.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns(new RestoredWindow("KS4 June 2026", true));
        var controller = Build();

        await controller.Restore(WindowId, CancellationToken.None);

        Assert.Equal($"KS4 June 2026 restored. {DeletedWindowsController.EndedExerciseAdvice}",
            controller.TempData[DeletedWindowsController.TempDataKey]);
    }

    [Fact]
    public async Task Restore_of_a_window_that_is_not_deleted_returns_not_found()
    {
        _deletedWindows.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns((RestoredWindow?)null);

        Assert.IsType<NotFoundResult>(await Build().Restore(WindowId, CancellationToken.None));
    }

    private static readonly DeletedWindowDto Deleted =
        new(WindowId, "KS4 June 2026", new DateTime(2026, 6, 15, 9, 30, 0, DateTimeKind.Utc), "admin@example.com");

    [Fact]
    public async Task ConfirmPurge_shows_the_page_and_deletes_nothing()
    {
        _deletedWindows.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns(Deleted);

        var view = Assert.IsType<ViewResult>(await Build().ConfirmPurge(WindowId, CancellationToken.None));

        Assert.Equal(DeletedWindowsController.PurgeView, view.ViewName);
        Assert.Equal("KS4 June 2026", Assert.IsType<PurgeWindowViewModel>(view.Model).WindowTitle);
        await _deletedWindows.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    [Fact]
    public async Task ConfirmPurge_of_a_window_that_is_not_deleted_returns_not_found()
    {
        _deletedWindows.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns((DeletedWindowDto?)null);

        Assert.IsType<NotFoundResult>(await Build().ConfirmPurge(WindowId, CancellationToken.None));
    }

    [Fact]
    public async Task Purge_with_the_window_name_deletes_permanently_and_says_so()
    {
        _deletedWindows.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns(Deleted);
        _deletedWindows.PurgeAsync(WindowId, Arg.Any<CancellationToken>()).Returns(true);
        var controller = Build();

        var result = await controller.Purge(WindowId, " KS4 June 2026 ", CancellationToken.None);

        Assert.Equal("/admin/deleted-windows", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal("KS4 June 2026 permanently deleted.", controller.TempData[DeletedWindowsController.TempDataKey]);
        await _deletedWindows.Received(1).PurgeAsync(WindowId, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null, CloseExerciseController.NameRequiredError)]
    [InlineData("  ", CloseExerciseController.NameRequiredError)]
    [InlineData("ks4 june 2026", CloseExerciseController.NameMismatchError)]
    public async Task Purge_without_the_exact_window_name_shows_an_error_and_deletes_nothing(
        string? typed, string expectedError)
    {
        _deletedWindows.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns(Deleted);
        var controller = Build();

        var result = await controller.Purge(WindowId, typed, CancellationToken.None);

        var model = Assert.IsType<PurgeWindowViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(typed, model.ConfirmWindowName);
        var errors = controller.ModelState[PurgeWindowViewModel.ConfirmWindowNameField]!.Errors;
        Assert.Equal(expectedError, Assert.Single(errors).ErrorMessage);
        await _deletedWindows.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }

    [Fact]
    public async Task Purge_of_a_window_that_is_not_deleted_returns_not_found_and_deletes_nothing()
    {
        _deletedWindows.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns((DeletedWindowDto?)null);

        Assert.IsType<NotFoundResult>(await Build().Purge(WindowId, "KS4 June 2026", CancellationToken.None));
        await _deletedWindows.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
    }
}
