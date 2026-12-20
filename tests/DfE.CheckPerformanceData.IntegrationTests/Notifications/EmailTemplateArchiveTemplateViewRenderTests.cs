using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>The no-JavaScript confirmation page for archiving a whole email template.</summary>
public sealed class EmailTemplateArchiveTemplateViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/ConfirmArchiveTemplate.cshtml";

    private static EmailTemplateArchiveTemplateViewModel Model(
        IReadOnlyList<string>? reasons = null, bool posted = false) => new()
        {
            Id = Guid.NewGuid(), Name = "Weekly digest", Reasons = reasons ?? [], Posted = posted
        };

    [Fact]
    public async Task WhenAllowed_AsksToConfirmAndPostsToTheArchiveUrl()
    {
        var model = Model();

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("<h1 class=\"govuk-heading-l\">Archive 'Weekly digest'?</h1>", html);
        Assert.Contains("People will no longer get emails from it, and it will be hidden from the template list and email rules. Past emails in the email log keep the template name.", html);
        Assert.Contains($"method=\"post\" action=\"/admin/notifications/templates/{model.Id}/archive\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("govuk-button--warning", html);
        Assert.Contains("Yes, archive template", html);
        Assert.Contains($"href=\"/admin/notifications/templates/{model.Id}\"", html);
    }

    [Fact]
    public async Task WhenRefused_ListsTheReasonsAndOffersNoArchiveButton()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            ViewPath, Model(["It is built in"]));

        Assert.Contains("You cannot archive this template because:", html);
        Assert.Contains("It is built in", html);
        Assert.DoesNotContain("Yes, archive template", html);
    }
}
