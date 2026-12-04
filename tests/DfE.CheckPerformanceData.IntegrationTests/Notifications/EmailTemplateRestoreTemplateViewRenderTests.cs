using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>The no-JavaScript confirmation page for restoring an archived email template.</summary>
public sealed class EmailTemplateRestoreTemplateViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/ConfirmRestoreTemplate.cshtml";

    [Fact]
    public async Task AsksToConfirmAndPostsToTheRestoreUrl()
    {
        var model = new EmailTemplateRestoreViewModel { Id = Guid.NewGuid(), Name = "Weekly digest" };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("<h1 class=\"govuk-heading-l\">Restore 'Weekly digest'?</h1>", html);
        Assert.Contains("It will be back in the template list and can be used in email rules again.", html);
        Assert.Contains($"method=\"post\" action=\"/admin/notifications/templates/{model.Id}/restore\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("Yes, restore template", html);
        Assert.Contains($"href=\"/admin/notifications/templates/{model.Id}\"", html);
        Assert.DoesNotContain("archive", html, StringComparison.OrdinalIgnoreCase);
    }
}
