using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.ViewComponents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.ViewComponents;

public sealed class RecentTemplateTestSendsViewComponentTests
{
    [Fact]
    public async Task Invoke_PassesServiceRowsToView()
    {
        var templateId = Guid.NewGuid();
        var testSends = Substitute.For<ITemplateTestSendService>();
        var rows = new[]
        {
            new TemplateTestSendRecord(DateTime.UtcNow, "Jane Admin", 2, "Own address", "j•••@e•••.uk", "ABCD1234", "Sent")
        };
        testSends.RecentAsync(templateId).Returns(rows);

        var component = new RecentTemplateTestSendsViewComponent(testSends);
        var result = await component.InvokeAsync(templateId);

        var view = Assert.IsType<ViewViewComponentResult>(result);
        Assert.Equal(rows, view.ViewData!.Model);
    }
}
