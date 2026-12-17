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
    public void AMissingUnsubscribeLink_DoesNotBlockSavingOrPublishing()
    {
        // The service adds the unsubscribe footer itself when the body does not place the link.
        foreach (var forPublish in new[] { false, true })
        {
            var errors = EmailTemplateValidator.Validate(
                EmailTemplateTriggers.PagePublished, "Subject", "{{PageTitle}} changed", forPublish);
            Assert.Empty(errors);
        }
    }

    [Fact]
    public void TheUnsubscribePlaceholder_IsNotRequiredToPublish()
    {
        var trigger = EmailTemplateCatalogue.ForTrigger(EmailTemplateTriggers.PagePublished)!;
        var placeholder = Assert.Single(trigger.Placeholders, p => p.Name == "UnsubscribeUrl");
        Assert.False(placeholder.RequiredToPublish);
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

    // ── A confirmation email is no use without its link ─────────────────────

    [Theory]
    [InlineData(EmailTemplateTriggers.ListSignupConfirmation)]
    [InlineData(EmailTemplateTriggers.PageFollowConfirmation)]
    public void PublishingAConfirmationTemplate_WithoutTheConfirmLink_IsRefused(string trigger)
    {
        var errors = EmailTemplateValidator.Validate(trigger, "Confirm", "Please confirm your address.", forPublish: true);

        var error = Assert.Single(errors, e => e.Field == "Body");
        Assert.Contains("{{ConfirmUrl}}", error.Message);
    }

    [Theory]
    [InlineData(EmailTemplateTriggers.ListSignupConfirmation)]
    [InlineData(EmailTemplateTriggers.PageFollowConfirmation)]
    public void AConfirmLinkInTheSubjectAlone_DoesNotCountAsTheLink(string trigger)
    {
        var errors = EmailTemplateValidator.Validate(trigger, "{{ConfirmUrl}}", "Please confirm.", forPublish: true);

        Assert.Contains(errors, e => e.Field == "Body" && e.Message.Contains("{{ConfirmUrl}}"));
    }

    [Theory]
    [InlineData(EmailTemplateTriggers.ListSignupConfirmation)]
    [InlineData(EmailTemplateTriggers.PageFollowConfirmation)]
    public void AConfirmationTemplate_WithTheConfirmLinkInTheBody_CanBePublished(string trigger)
    {
        var errors = EmailTemplateValidator.Validate(trigger, "Confirm", "[Confirm]({{ConfirmUrl}})", forPublish: true);

        Assert.DoesNotContain(errors, e => e.Message.Contains("ConfirmUrl"));
    }

    [Theory]
    [InlineData(EmailTemplateTriggers.ListSignupConfirmation)]
    [InlineData(EmailTemplateTriggers.PageFollowConfirmation)]
    public void SavingADraftConfirmationTemplate_WithoutTheConfirmLink_IsAllowed(string trigger)
    {
        var errors = EmailTemplateValidator.Validate(trigger, "Confirm", "Work in progress.", forPublish: false);

        Assert.DoesNotContain(errors, e => e.Message.Contains("ConfirmUrl"));
    }

    // ── Fallback syntax ─────────────────────────────────────────────────────

    [Fact]
    public void FallbackOnALink_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm", "{{ConfirmUrl|x}}", forPublish: false);

        Assert.Contains(errors, e => e.Message.Contains("cannot have a fallback"));
    }

    // The service builds a list block itself and drops it when there is nothing to list, so a
    // fallback beside one is never shown. Accepting it would tell the editor it does something.
    [Fact]
    public void FallbackOnAList_IsAnError()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PageDigest, "Changes", "{{DigestItems|Nothing changed}}", forPublish: false);

        Assert.Contains(errors, e => e.Message == "{{DigestItems}} is a list, so it cannot have a fallback");
    }

    // On the list confirmation email the names are never filled in, so without a fallback a published
    // email would read "Dear ,".
    [Fact]
    public void ANamePlaceholderThatIsAlwaysBlank_NeedsAFallbackToPublish()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm", "Dear {{FirstName}}, {{ConfirmUrl}}", forPublish: true);

        Assert.Contains(errors, e => e.Field == "Body"
            && e.Message == "{{FirstName}} is always blank in this email. Add a fallback such as {{FirstName|there}}");
    }

    [Fact]
    public void ANamePlaceholderThatIsAlwaysBlank_WithAFallback_CanBePublished()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm", "Dear {{FirstName|there}}, {{ConfirmUrl}}", forPublish: true);

        Assert.DoesNotContain(errors, e => e.Message.Contains("always blank"));
    }

    [Fact]
    public void ANamePlaceholderThatIsFilledIn_NeedsNoFallbackToPublish()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListJoined, "Welcome", "Dear {{FirstName}}, welcome to {{ListName}}. {{UnsubscribeUrl}}", forPublish: true);

        Assert.DoesNotContain(errors, e => e.Message.Contains("always blank"));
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

    [Theory]
    [InlineData("Hello {{{PageTitle}}}")]
    [InlineData("Hello {{PageTitle}")]
    [InlineData("Hello {PageTitle}}")]
    [InlineData("Hello {{PageTitle}} and {{PageUrl}}}")]
    public void StrayCurlyBrackets_AreAnErrorOnSaveAndOnPublish(string body)
    {
        foreach (var forPublish in new[] { false, true })
        {
            var errors = EmailTemplateValidator.Validate(
                EmailTemplateTriggers.PagePublished, "Subject", body + " {{PageUrl}} {{ManageUrl}} {{UnsubscribeUrl}}", forPublish);

            var error = Assert.Single(errors, e => e.Message.Contains("exactly two curly brackets"));
            Assert.Equal("Body", error.Field);
        }
    }

    [Fact]
    public void StrayCurlyBracketsInTheSubject_AreReportedAgainstTheSubject()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "About {{{PageTitle}}}", "Body", forPublish: false);

        Assert.Contains(errors, e => e.Field == "Subject" && e.Message.Contains("exactly two curly brackets"));
    }

    [Theory]
    [InlineData("Hello {{}}")]
    [InlineData("Hello {{  }}")]
    [InlineData("Hello {{|there}}")]
    public void APlaceholderWithNoName_IsAnError(string body)
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", body, forPublish: false);

        var error = Assert.Single(errors, e => e.Message.Contains("needs a name"));
        Assert.Equal("Body", error.Field);
    }

    [Fact]
    public void WellFormedPlaceholders_RaiseNoBracketErrors()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "About {{PageTitle|this page}}",
            "{{PageTitle}} {{ PageUrl }} {{ManageUrl}} {{UnsubscribeUrl}}", forPublish: true);

        Assert.DoesNotContain(errors, e => e.Message.Contains("curly") || e.Message.Contains("needs a name"));
    }

    [Fact]
    public void TheSignupConfirmationNamePlaceholders_AreStillAllowed_SoPublishedTemplatesStayValid()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.ListSignupConfirmation, "Confirm",
            "Hello {{FirstName|there}} {{LastName|there}} [Confirm]({{ConfirmUrl}})", forPublish: true);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("FirstName")]
    [InlineData("LastName")]
    public void TheSignupConfirmationNamePlaceholders_AreDescribedAsAlwaysBlank_WithABlankSample(string name)
    {
        var trigger = EmailTemplateCatalogue.Triggers.Single(t => t.Trigger == EmailTemplateTriggers.ListSignupConfirmation);
        var placeholder = Assert.Single(trigger.Placeholders, p => p.Name == name);

        Assert.Contains("always blank", placeholder.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, placeholder.SampleValue);
    }

    [Fact]
    public void DigestTemplate_WithoutDigestItems_CannotBePublished()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PageDigest, "Pages that changed", "Nothing listed here.", forPublish: true);

        var error = Assert.Single(errors, e => e.Field == "Body");
        Assert.Contains("{{DigestItems}}", error.Message);
    }

    [Fact]
    public void DigestTemplate_WithDigestItems_CanBePublished()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PageDigest, "Pages that changed", "{{DigestItems}}", forPublish: true);

        Assert.Empty(errors);
    }
}
