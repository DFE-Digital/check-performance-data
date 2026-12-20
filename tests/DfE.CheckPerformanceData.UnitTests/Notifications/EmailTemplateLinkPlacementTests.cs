using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// A link placeholder carries a private token. It must be the whole destination of a link, or stand
// on a line of its own, so a template can never build "https://other-site/?u={{ManageUrl}}".
public sealed class EmailTemplateLinkPlacementTests
{
    private const string Base = "https://cpd.example";

    public static TheoryData<string, string, string> Misplaced => new()
    {
        { EmailTemplateTriggers.PagePublished, "[Manage](https://tracker.example/r?u={{ManageUrl}})", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[Manage](https://tracker.example/{{ManageUrl}}/x)", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "https://tracker.example/r?u={{UnsubscribeUrl}}", "UnsubscribeUrl" },
        { EmailTemplateTriggers.PagePublished, "[{{ManageUrl}}](https://evil.example)", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "<{{ManageUrl}}>", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "{{ManageUrl}}&x=1", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "Go {{ManageUrl}}.evil.example", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "Go {{ManageUrl}}?x=1", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "x{{ManageUrl}}", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[Manage]({{ManageUrl}}?next=https://evil.example)", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[a]({{PageUrl}}) and https://x.example/?u={{PageUrl}}", "PageUrl" },
        { EmailTemplateTriggers.ListSignupConfirmation, "[Confirm](https://t.example/r?u={{ConfirmUrl}})", "ConfirmUrl" },
        { EmailTemplateTriggers.PagePublished, "[Manage](https://tracker.example/r({{ManageUrl}}))", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[Manage](https://tracker.example/?u='{{ManageUrl}}')", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "r({{ManageUrl}})", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "'{{ManageUrl}}'", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "\"{{ManageUrl}}\"", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "(see {{ManageUrl}})", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[Manage]({{ManageUrl}} \"title\")", "ManageUrl" },
        { EmailTemplateTriggers.PagePublished, "[x](https://a.example/ {{ManageUrl}})", "ManageUrl" },
    };

    [Theory]
    [MemberData(nameof(Misplaced))]
    public void ALinkPlaceholderInsideOtherText_IsRejected_WithAClearMessage(string trigger, string body, string name)
    {
        var errors = EmailTemplateValidator.Validate(trigger, "Subject", body, forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Body" && e.Message.Contains($"{{{{{name}}}}}"));
        Assert.Contains($"[words for the link]({{{{{name}}}}})", error.Message);
        Assert.Contains("stand apart", error.Message);
    }

    [Theory]
    [InlineData("[Manage your emails]({{ManageUrl}})")]
    [InlineData("[A]({{ManageUrl}}) or [B]({{UnsubscribeUrl}}).")]
    [InlineData("Manage:\n\n{{ManageUrl}}\n\nThanks")]
    [InlineData("{{ManageUrl}}")]
    [InlineData("To stop these emails, go to {{UnsubscribeUrl}}.")]
    [InlineData("Go to {{ManageUrl}} now")]
    [InlineData("Link: {{ManageUrl}}, then more; {{UnsubscribeUrl}}!")]
    [InlineData("^ [Manage]({{ManageUrl}})")]
    public void ALinkPlaceholderApartFromOtherAddresses_IsAccepted(string body)
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject", body, forPublish: false);

        Assert.DoesNotContain(errors, e => e.Message.Contains("stand apart"));
    }

    [Theory]
    [InlineData("[Name](https://survey.example/?n={{PageTitle}})")]
    [InlineData("[Name]({{PageTitle}})")]
    public void ATextPlaceholderInsideALinkAddress_IsRefusedAtRender(string body)
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Zebra", ["PageUrl"] = Base + "/p",
            ["ManageUrl"] = Base + "/email/preferences/secret", ["UnsubscribeUrl"] = Base + "/email/stop/secret"
        };

        var rendered = EmailTemplateRenderer.Render(EmailTemplateTriggers.PagePublished, "S", body, values, Base);

        Assert.Contains("PageTitle", rendered.RejectedLinks);
        Assert.DoesNotContain("Zebra", rendered.Body);
    }

    [Fact]
    public void AUrlPlaceholderInTheSubject_IsRefusedAtRender()
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Page", ["PageUrl"] = Base + "/p",
            ["ManageUrl"] = Base + "/email/preferences/secret", ["UnsubscribeUrl"] = Base + "/email/stop/secret"
        };

        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "Go {{ManageUrl}}", "Hello {{UnsubscribeUrl}}", values, Base);

        Assert.Contains("ManageUrl", rendered.RejectedLinks);
        Assert.DoesNotContain("secret", rendered.Subject);
    }

    [Fact]
    public void EveryPlacementError_IsAlsoRaisedOnPublish()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PagePublished, "Subject",
            "[Page]({{PageUrl}})\n[x](https://t.example/?u={{ManageUrl}})", forPublish: true);

        Assert.Contains(errors, e => e.Message.Contains("{{ManageUrl}}") && e.Message.Contains("stand apart"));
    }

    [Fact]
    public void EverySeededTemplate_PassesTheStrictCheck()
    {
        foreach (var template in EmailTemplateCatalogue.SystemTemplates)
        {
            var errors = EmailTemplateValidator.Validate(
                template.Trigger, template.DefaultSubject, template.DefaultBody, forPublish: true);

            Assert.True(errors.Count == 0, $"{template.Key}: {string.Join("; ", errors.Select(e => e.Message))}");
        }
    }

    [Theory]
    [InlineData("[Manage](https://tracker.example/r?u={{ManageUrl}})")]
    [InlineData("{{ManageUrl}}&x=1")]
    [InlineData("[Manage](https://tracker.example/r({{ManageUrl}}))")]
    [InlineData("r({{ManageUrl}})")]
    [InlineData("'{{ManageUrl}}'")]
    public void TheRenderer_RefusesAMisplacedLink_AndMarksTheEmailNotSendable(string body)
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Page", ["PageUrl"] = Base + "/p",
            ["ManageUrl"] = Base + "/email/preferences/secret", ["UnsubscribeUrl"] = Base + "/email/stop/secret"
        };

        var rendered = EmailTemplateRenderer.Render(EmailTemplateTriggers.PagePublished, "S", body, values, Base);

        Assert.Contains("ManageUrl", rendered.RejectedLinks);
        Assert.DoesNotContain("secret", rendered.Body.Replace(Base + "/email/stop/secret", string.Empty));
    }

    [Fact]
    public void TheRenderer_StillFillsAWellPlacedLink()
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Page", ["PageUrl"] = Base + "/p",
            ["ManageUrl"] = Base + "/email/preferences/secret", ["UnsubscribeUrl"] = Base + "/email/stop/secret"
        };

        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "S", "[Manage]({{ManageUrl}})\n\n{{UnsubscribeUrl}}", values, Base);

        Assert.Empty(rendered.RejectedLinks);
        Assert.Contains($"]({Base}/email/preferences/secret)", rendered.Body);
    }
}
