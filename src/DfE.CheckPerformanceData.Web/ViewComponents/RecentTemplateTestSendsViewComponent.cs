using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

// Renders the same "recent test sends" table on the template admin page that the test-send page
// itself shows (issue asked for it on the template screen). A ViewComponent rather than adding to
// EmailTemplatesAdminController's own view model, so that controller and its tests do not need to
// change to pick up a feature owned elsewhere.
public sealed class RecentTemplateTestSendsViewComponent(ITemplateTestSendService testSends) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid templateId)
    {
        var recent = await testSends.RecentAsync(templateId);
        return View(recent);
    }
}
