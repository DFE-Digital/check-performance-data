using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>The no-JavaScript confirmation page for deleting a whole email template.</summary>
public sealed class EmailTemplateDeleteTemplateViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/ConfirmDeleteTemplate.cshtml";

    private static EmailTemplateDeleteTemplateViewModel Model(
        IReadOnlyList<string>? reasons = null, bool posted = false) => new()
        {
            Id = Guid.NewGuid(), Name = "Weekly digest", Reasons = reasons ?? [], Posted = posted
        };

    [Fact]
    public async Task WhenAllowed_AsksToConfirmAndPostsToTheDeleteUrl()
    {
        var model = Model();

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("<h1 class=\"govuk-heading-l\">Delete 'Weekly digest'?</h1>", html);
        Assert.Contains("This cannot be undone. Past emails in the email log keep the template name.", html);
        Assert.Contains($"method=\"post\" action=\"/admin/notifications/templates/{model.Id}/delete\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("govuk-button--warning", html);
        Assert.Contains("Yes, delete template", html);
        Assert.Contains($"href=\"/admin/notifications/templates/{model.Id}\"", html);
    }

    [Fact]
    public async Task WhenRefused_ListsTheReasonsAndOffersNoDeleteButton()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            ViewPath, Model(["It is built in"]));

        Assert.Contains("You cannot delete this template because:", html);
        Assert.Contains("It is built in", html);
        Assert.DoesNotContain("Yes, delete template", html);
    }
}
