using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The "you are now following this page" email is a seeded template that administrators can edit,
// like the two confirmation emails. These tests pin the catalogue entry that makes that so.
public class PageFollowWelcomeTemplateTests
{
    [Fact]
    public void TheCatalogue_OffersAPageFollowWelcomeTrigger_WithThePlaceholdersTheEmailNeeds()
    {
        var trigger = EmailTemplateCatalogue.ForTrigger(EmailTemplateTriggers.PageFollowWelcome);

        Assert.NotNull(trigger);
        Assert.Contains(EmailTemplateTriggers.PageFollowWelcome, EmailTemplateTriggers.All);
        var names = trigger!.Placeholders.Select(p => p.Name).ToList();
        Assert.Contains("PageTitle", names);
        Assert.Contains("PageUrl", names);
        Assert.Contains("UnsubscribeUrl", names);
        Assert.DoesNotContain("ConfirmUrl", names);
    }

    [Fact]
    public void TheSeededTemplate_IsKeyedPageFollowWelcome_AndNamedForTheAdminList()
    {
        var template = Assert.Single(
            EmailTemplateCatalogue.SystemTemplates, t => t.Key == EmailTemplateCatalogue.PageFollowWelcomeKey);

        Assert.Equal("page-follow-welcome", template.Key);
        Assert.Equal("Page follow welcome", template.Name);
        Assert.Equal(EmailTemplateTriggers.PageFollowWelcome, template.Trigger);
        Assert.Contains("{{PageTitle}}", template.DefaultSubject);
        Assert.Contains("{{PageUrl}}", template.DefaultBody);
        Assert.Single(
            System.Text.RegularExpressions.Regex.Matches(template.DefaultBody, @"\{\{UnsubscribeUrl\}\}"));
    }

    [Fact]
    public void TheSeededTemplate_IsValidForPublishing()
    {
        var template = Assert.Single(
            EmailTemplateCatalogue.SystemTemplates, t => t.Key == EmailTemplateCatalogue.PageFollowWelcomeKey);

        var errors = EmailTemplateValidator.Validate(
            template.Trigger, template.DefaultSubject, template.DefaultBody, forPublish: true);

        Assert.Empty(errors);
    }
}
