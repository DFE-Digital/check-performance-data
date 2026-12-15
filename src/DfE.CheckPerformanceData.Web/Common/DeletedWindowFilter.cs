using DfE.CheckPerformanceData.Application.WindowManagement;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DfE.CheckPerformanceData.Web.Common;

/// <summary>
/// Stops every page from acting on a deleted checking window (fail closed).
/// </summary>
/// <remarks>
/// The query filters hide a deleted window and its rows, but its blobs stay. A page that reads a
/// blob by window id, such as a download or an evidence file, would still find it. This filter runs
/// before each action that has a window id in its route, so no action runs for a deleted window:
/// <list type="bullet">
/// <item>An admin page under <c>/admin/windows/</c> (route value <c>id</c> or <c>windowId</c>) shows
/// a page that says the window was deleted, with a link to Deleted windows.</item>
/// <item>A school page (route value <c>windowId</c>) redirects to the landing page with a message.
/// It never returns 404.</item>
/// </list>
/// A window id that no window has is not a deleted window. That request goes on as before.
/// </remarks>
public sealed class DeletedWindowFilter(IDeletedWindowService deletedWindows, ITempDataDictionaryFactory tempDataFactory)
    : IAsyncActionFilter
{
    /// <summary>The message a school sees on the landing page.</summary>
    public const string SchoolMessage = "This checking window is no longer available.";

    public const string AdminView = "~/Views/WindowAdmin/WindowDeleted.cshtml";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var isAdmin = context.HttpContext.Request.Path.StartsWithSegments("/admin");
        var isAdminWindow = context.HttpContext.Request.Path.StartsWithSegments("/admin/windows");

        Guid? windowId = isAdminWindow
            ? RouteGuid(context, "id") ?? RouteGuid(context, "windowId")
            : isAdmin ? null : RouteGuid(context, "windowId");

        if (windowId is { } id
            && await deletedWindows.IsDeletedAsync(id, context.HttpContext.RequestAborted))
        {
            context.Result = isAdmin ? AdminResult(context) : SchoolResult(context);
            return;
        }

        await next();
    }

    private static Guid? RouteGuid(ActionExecutingContext context, string key) =>
        context.RouteData.Values.TryGetValue(key, out var value)
        && Guid.TryParse(value?.ToString(), out var id)
            ? id
            : null;

    private ViewResult AdminResult(ActionExecutingContext context) =>
        new()
        {
            ViewName = AdminView,
            StatusCode = StatusCodes.Status404NotFound,
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), context.ModelState),
            TempData = tempDataFactory.GetTempData(context.HttpContext)
        };

    private RedirectResult SchoolResult(ActionExecutingContext context)
    {
        var tempData = tempDataFactory.GetTempData(context.HttpContext);
        tempData[ClosedExerciseGuard.TempDataKey] = SchoolMessage;
        return new RedirectResult("/LandingPage");
    }
}
