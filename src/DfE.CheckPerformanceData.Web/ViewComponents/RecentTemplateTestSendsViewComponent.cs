using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

// Renders the recent test sends table on the template admin page as well as on the test-send page,
// from the same service. A view component keeps EmailTemplatesAdminController's view model
// unchanged.
public sealed class RecentTemplateTestSendsViewComponent(ITemplateTestSendService testSends) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(Guid templateId)
    {
        var recent = await testSends.RecentAsync(templateId);
        return View(recent);
    }
}
