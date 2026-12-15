using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Web.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

public class DeletedWindowFilterTests
{
    private static readonly Guid Deleted = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Live = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private readonly IDeletedWindowService _deletedWindows = Substitute.For<IDeletedWindowService>();
    private readonly ITempDataDictionaryFactory _tempDataFactory = Substitute.For<ITempDataDictionaryFactory>();
    private readonly TempDataDictionary _tempData;

    public DeletedWindowFilterTests()
    {
        _deletedWindows.IsDeletedAsync(Deleted, Arg.Any<CancellationToken>()).Returns(true);
        _deletedWindows.IsDeletedAsync(Live, Arg.Any<CancellationToken>()).Returns(false);
        _tempData = new TempDataDictionary(new DefaultHttpContext(), Substitute.For<ITempDataProvider>());
        _tempDataFactory.GetTempData(Arg.Any<HttpContext>()).Returns(_tempData);
    }

    private Task<(ActionExecutingContext Context, bool NextRan)> RunAsync(string path, params (string Key, object Value)[] route) =>
        RunAsync(path, query: null, arguments: null, route);

    private async Task<(ActionExecutingContext Context, bool NextRan)> RunAsync(
        string path, string? query, Dictionary<string, object?>? arguments, params (string Key, object Value)[] route)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = path;
        if (query is not null)
            httpContext.Request.QueryString = new QueryString(query);
        var routeData = new RouteData();
        foreach (var (key, value) in route)
            routeData.Values[key] = value;

        var context = new ActionExecutingContext(
            new ActionContext(httpContext, routeData, new ActionDescriptor()),
            [], arguments ?? new Dictionary<string, object?>(), controller: new object());

        var nextRan = false;
        await new DeletedWindowFilter(_deletedWindows, _tempDataFactory).OnActionExecutionAsync(context, () =>
        {
            nextRan = true;
            return Task.FromResult(new ActionExecutedContext(context, [], new object()));
        });
        return (context, nextRan);
    }

    [Theory]
    [InlineData("/admin/windows/summary/x", "id")]
    [InlineData("/admin/windows/x/requests", "windowId")]
    public async Task An_admin_window_page_for_a_deleted_window_says_it_was_deleted(string path, string key)
    {
        var (context, nextRan) = await RunAsync(path, (key, Deleted.ToString()));

        Assert.False(nextRan);
        var view = Assert.IsType<ViewResult>(context.Result);
        Assert.Equal(DeletedWindowFilter.AdminView, view.ViewName);
        Assert.Equal(StatusCodes.Status404NotFound, view.StatusCode);
    }

    [Theory]
    [InlineData("/CheckYourPupilData/x")]
    [InlineData("/Journey/x/summary")]
    [InlineData("/x/AmendmentRequests/REF/evidence/file.pdf")]
    public async Task A_school_page_for_a_deleted_window_redirects_to_the_landing_page_with_a_message(string path)
    {
        var (context, nextRan) = await RunAsync(path, ("windowId", Deleted.ToString()));

        Assert.False(nextRan);
        Assert.Equal("/LandingPage", Assert.IsType<RedirectResult>(context.Result).Url);
        Assert.Equal(DeletedWindowFilter.SchoolMessage, _tempData[ClosedExerciseGuard.TempDataKey]);
    }

    [Theory]
    [InlineData("/admin/windows/summary/x", "id")]
    [InlineData("/CheckYourPupilData/x", "windowId")]
    public async Task A_page_for_a_window_that_is_not_deleted_runs(string path, string key)
    {
        var (context, nextRan) = await RunAsync(path, (key, Live.ToString()));

        Assert.True(nextRan);
        Assert.Null(context.Result);
    }

    // Restore must reach a deleted window, so the Deleted windows routes are outside admin/windows.
    [Fact]
    public async Task The_deleted_windows_routes_run_for_a_deleted_window()
    {
        var (_, nextRan) = await RunAsync("/admin/deleted-windows/x/restore", ("id", Deleted.ToString()));

        Assert.True(nextRan);
    }

    // An id on another admin page is not a window id.
    [Fact]
    public async Task Another_admin_page_is_not_checked()
    {
        var (_, nextRan) = await RunAsync("/admin/egress/runs/x", ("id", Deleted.ToString()));

        Assert.True(nextRan);
        await _deletedWindows.DidNotReceiveWithAnyArgs().IsDeletedAsync(default, default);
    }

    [Fact]
    public async Task A_page_with_no_window_id_is_not_checked()
    {
        var (_, nextRan) = await RunAsync("/LandingPage");

        Assert.True(nextRan);
        await _deletedWindows.DidNotReceiveWithAnyArgs().IsDeletedAsync(default, default);
    }

    // The suggestions endpoints take the window id from the query string. They read blobs, which a
    // soft delete keeps.
    [Theory]
    [InlineData("/pupils/suggestions")]
    [InlineData("/results/suggestions")]
    public async Task A_school_endpoint_with_a_deleted_window_id_in_the_query_string_does_not_run(string path)
    {
        var (context, nextRan) = await RunAsync(path, $"?windowId={Deleted}&query=al", arguments: null);

        Assert.False(nextRan);
        Assert.Equal("/LandingPage", Assert.IsType<RedirectResult>(context.Result).Url);
    }

    [Fact]
    public async Task A_school_endpoint_with_a_deleted_window_id_as_a_bound_argument_does_not_run()
    {
        var (_, nextRan) = await RunAsync("/pupils/suggestions", query: null,
            arguments: new Dictionary<string, object?> { ["windowId"] = Deleted });

        Assert.False(nextRan);
    }

    [Fact]
    public async Task An_admin_page_with_a_deleted_window_id_in_the_query_string_says_it_was_deleted()
    {
        var (context, nextRan) = await RunAsync("/admin/egress", $"?windowId={Deleted}", arguments: null);

        Assert.False(nextRan);
        Assert.Equal(DeletedWindowFilter.AdminView, Assert.IsType<ViewResult>(context.Result).ViewName);
    }

    [Fact]
    public async Task A_query_string_window_id_that_is_not_deleted_runs()
    {
        var (_, nextRan) = await RunAsync("/pupils/suggestions", $"?windowId={Live}", arguments: null);

        Assert.True(nextRan);
    }
}
