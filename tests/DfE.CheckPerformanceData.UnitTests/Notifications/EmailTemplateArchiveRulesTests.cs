using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailTemplateArchiveRulesTests
{
    [Fact]
    public void ACustomTemplateNothingUses_HasNoReasons()
    {
        var reasons = EmailTemplateArchiveRules.Reasons("my-custom-email", []);

        Assert.Empty(reasons);
    }

    [Theory]
    [InlineData(IPagePublishNotifier.PageChangedTemplateKey)]
    [InlineData(EmailTemplateCatalogue.ListSignupConfirmationKey)]
    [InlineData(EmailTemplateCatalogue.PageFollowConfirmationKey)]
    [InlineData(EmailTemplateCatalogue.PageFollowWelcomeKey)]
    public void ABuiltInTemplate_IsRefused(string key)
    {
        var reasons = EmailTemplateArchiveRules.Reasons(key, []);

        Assert.Equal(["It is built in"], reasons);
    }

    [Fact]
    public void EveryTemplateInTheCatalogue_IsBuiltIn()
    {
        foreach (var system in EmailTemplateCatalogue.SystemTemplates)
        {
            Assert.Contains("It is built in", EmailTemplateArchiveRules.Reasons(system.Key.ToUpperInvariant(), []));
        }
    }

    [Fact]
    public void EachRuleUsingTheTemplate_GivesItsOwnReason()
    {
        var reasons = EmailTemplateArchiveRules.Reasons("my-custom-email", ["Guidance changes", "Results updates"]);

        Assert.Equal(
            ["The email rule 'Guidance changes' uses it", "The email rule 'Results updates' uses it"],
            reasons);
    }

    [Fact]
    public void ABuiltInTemplateUsedByARule_GivesBothReasons()
    {
        var reasons = EmailTemplateArchiveRules.Reasons(IPagePublishNotifier.PageChangedTemplateKey, ["Site-wide"]);

        Assert.Equal(["It is built in", "The email rule 'Site-wide' uses it"], reasons);
    }
}
