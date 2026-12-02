using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailTemplateValidatorTests
{
    [Fact]
    public void AnUnknownPlaceholder_IsAnErrorNamingItAndListingTheValidOnes()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "Body {{NotAPlaceholder}}", forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Body");
        Assert.Contains("{{NotAPlaceholder}}", error.Message);
        Assert.Contains("{{PageTitle}}, {{PageUrl}}, {{ManageUrl}} and {{UnsubscribeUrl}}", error.Message);
    }

    [Fact]
    public void APlaceholderForADifferentTrigger_IsAnErrorSayingWhereItBelongs()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "Body {{ListName}}", forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Body");
        Assert.Contains("{{ListName}}", error.Message);
        Assert.Contains("Someone asks to join a mailing list and must confirm their address", error.Message);
    }

    [Fact]
    public void ErrorsAreReportedAgainstTheFieldTheyAreIn()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "{{NotAPlaceholder}}", "Body", forPublish: false);

        var error = Assert.Single(errors);
        Assert.Equal("Subject", error.Field);
    }

    [Fact]
    public void ANotifyStylePlaceholder_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "((page title)) changed", forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Body");
        Assert.Contains("((page title))", error.Message);
        Assert.Contains("{{PageTitle}}", error.Message);
    }

    [Fact]
    public void TheSamePlaceholderTwice_IsReportedOnce()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "{{Nope}} and {{Nope}} again", forPublish: false);

        Assert.Single(errors, e => e.Field == "Body");
    }

    [Fact]
    public void ABlankSubjectOrBody_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "", "", forPublish: false);

        Assert.Contains(errors, e => e.Field == "Subject" && e.Message == "Enter a subject");
        Assert.Contains(errors, e => e.Field == "Body" && e.Message == "Enter the email");
    }

    [Fact]
    public void ASubjectOver500Characters_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, new string('x', 501), "Body", forPublish: false);

        Assert.Contains(errors, e => e.Field == "Subject" && e.Message == "Subject must be 500 characters or fewer");
    }

    [Fact]
    public void AMissingUnsubscribeLink_BlocksPublishingButNotSaving()
    {
        var savingErrors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "{{PageTitle}} changed", forPublish: false);
        Assert.Empty(savingErrors);

        var publishingErrors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", "{{PageTitle}} changed", forPublish: true);
        Assert.Contains(publishingErrors, e => e.Field == "Body" && e.Message.Contains("{{UnsubscribeUrl}}"));
    }

    [Fact]
    public void ARequiredLinkInTheSubjectOnly_StillBlocksPublishing()
    {
        // A subject is plain text, so a required link placed there is not a link the recipient
        // can click. It must not count as present.
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject {{UnsubscribeUrl}}", "{{PageTitle}} changed",
            forPublish: true);

        Assert.Contains(errors, e => e.Field == "Body" && e.Message.Contains("{{UnsubscribeUrl}}"));
    }

    [Fact]
    public void ALinkPlaceholderInTheSubject_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject {{PageUrl}}", "Body", forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Subject" && e.Message.Contains("{{PageUrl}}"));
        Assert.Contains("cannot go in the subject", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(SystemTemplateCases))]
    public void TheDefaultSystemTemplates_AreValidForPublishing(SystemEmailTemplate template)
    {
        var errors = EmailTemplateValidator.Validate(
            template.Trigger, template.DefaultSubject, template.DefaultBody, forPublish: true);

        Assert.Empty(errors);
    }

    [Fact]
    public void TheDefaultPageChangeEmail_HasExactlyOneUnsubscribeLink_TheServicesOwn()
    {
        // The Notify template does not add its own link. The email shows only the service link,
        // which uses the same token as the one-click header.
        var template = Assert.Single(
            EmailTemplateCatalogue.SystemTemplates, t => t.Trigger == EmailTemplateTriggers.PagePublished);

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(template.DefaultBody, @"\{\{UnsubscribeUrl\}\}"));
        Assert.DoesNotContain(
            "unsubscribe", template.DefaultBody.Replace("{{UnsubscribeUrl}}", string.Empty),
            StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerable<object[]> SystemTemplateCases() =>
        EmailTemplateCatalogue.SystemTemplates.Select(t => new object[] { t });

    [Fact]
    public void EveryPlaceholderInTheCatalogue_HasASampleValueThatPassesTheLinkGuard()
    {
        const string baseUrl = "https://cpd.example.gov.uk/";
        foreach (var trigger in EmailTemplateCatalogue.Triggers)
        {
            foreach (var placeholder in trigger.Placeholders.Where(p => p.Kind == PlaceholderKind.Url))
            {
                var absolute = EmailLinkGuard.Absolute(placeholder.SampleValue, baseUrl);
                Assert.True(
                    EmailLinkGuard.TryCheck(absolute, baseUrl, out _),
                    $"{trigger.Trigger}.{placeholder.Name} sample '{placeholder.SampleValue}' failed the link guard.");
            }
        }
    }

    // Every place in the codebase that sends by a fixed template key, rather than through the rules
    // engine, refers to a constant rather than a repeated string literal — this is what would catch
    // one of those constants drifting away from the catalogue's own key for the same template.
    [Fact]
    public void EveryKeyTheCodeSendsBy_IsASystemTemplate()
    {
        var systemKeys = EmailTemplateCatalogue.SystemTemplates
            .Select(t => t.Key).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(IPagePublishNotifier.PageChangedTemplateKey, systemKeys);
        Assert.Contains(EmailTemplateCatalogue.ListSignupConfirmationKey, systemKeys);
    }

    // ── Fallback syntax ─────────────────────────────────────────────────────

    [Fact]
    public void FallbackOnALink_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm", "{{ConfirmUrl|x}}", forPublish: false);

        Assert.Contains(errors, e => e.Message.Contains("cannot have a fallback"));
    }

    [Fact]
    public void FallbackOverFiftyCharacters_IsAnError()
    {
        var longFallback = new string('a', 51);
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm",
            $"{{{{FirstName|{longFallback}}}}} {{{{ConfirmUrl}}}}", forPublish: false);

        Assert.Contains(errors, e => e.Message.Contains("50 characters or fewer"));
    }

    [Fact]
    public void FirstNameAndLastName_AreValidForTheListConfirmation()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Hello {{FirstName}} {{LastName}}",
            "{{ConfirmUrl}}", forPublish: false);

        Assert.DoesNotContain(errors, e => e.Message.Contains("FirstName") || e.Message.Contains("LastName"));
    }

    [Fact]
    public void FirstName_IsNotValidForAPageChangedEmail()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "x", "Hello {{FirstName}}", forPublish: false);

        Assert.Contains(errors, e => e.Message.Contains("can only be used in emails for"));
    }

    [Fact]
    public void TheDefaultSystemTemplates_PutEveryRequiredLinkInTheBody()
    {
        foreach (var template in EmailTemplateCatalogue.SystemTemplates)
        {
            var trigger = EmailTemplateCatalogue.Triggers.Single(t => t.Trigger == template.Trigger);
            foreach (var required in trigger.Placeholders.Where(p => p.RequiredToPublish))
            {
                Assert.Contains(
                    $"{{{{{required.Name}}}}}", template.DefaultBody, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("FirstName")]
    [InlineData("LastName")]
    public void TheNamePlaceholders_SayTheyCanBeBlank_AndPointAtTheFallbackSyntax(string name)
    {
        var trigger = EmailTemplateCatalogue.ForTrigger(EmailTemplateTriggers.ListSignupConfirmation)!;
        var placeholder = Assert.Single(trigger.Placeholders, p => p.Name == name);

        Assert.Contains("{{" + name + "|", placeholder.Description);
    }
}
