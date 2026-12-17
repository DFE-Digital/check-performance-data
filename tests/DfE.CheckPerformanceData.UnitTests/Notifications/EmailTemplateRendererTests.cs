using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailTemplateRendererTests
{
    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public void FillsPlaceholdersInSubjectAndBody()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished,
            "{{PageTitle}} changed", "See {{PageTitle}} for details.",
            Values(("PageTitle", "Exclusions")), null);

        Assert.Equal("Exclusions changed", rendered.Subject);
        Assert.Equal("See Exclusions for details.", rendered.Body);
    }

    private const string UnsubscribeLink = "https://cpd.example.gov.uk/notifications/unsubscribe/tok";

    [Fact]
    public void PageChangeBodyWithoutTheUnsubscribePlaceholder_GetsTheFooterOnce()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "See {{PageTitle}}.",
            Values(("PageTitle", "Exclusions"), ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.Equal(
            "See Exclusions.\n\n[Stop getting emails about this page](" + UnsubscribeLink + ")",
            rendered.Body);
    }

    [Theory]
    [InlineData("See {{PageTitle}}. [Stop]({{UnsubscribeUrl}})")]
    [InlineData("See {{PageTitle}}. [Stop]({{ unsubscribeurl }})")]
    public void PageChangeBodyThatPlacesTheLink_GetsNoFooter(string body)
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", body,
            Values(("PageTitle", "Exclusions"), ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(rendered.Body, "unsubscribe/tok"));
        Assert.DoesNotContain("Stop getting emails", rendered.Body);
    }

    [Fact]
    public void PageFollowWelcomeBodyWithoutTheUnsubscribePlaceholder_GetsTheFooter()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageFollowWelcome, "x", "You follow {{PageTitle}}.",
            Values(("PageTitle", "Exclusions"), ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.Equal(
            "You follow Exclusions.\n\n[Stop getting emails about this page](" + UnsubscribeLink + ")",
            rendered.Body);
    }

    [Fact]
    public void OtherTriggers_NeverGetTheUnsubscribeFooter()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "Confirm {{ConfirmUrl}}",
            Values(("ConfirmUrl", "https://cpd.example.gov.uk/c"), ("UnsubscribeUrl", "https://cpd.example.gov.uk/u")),
            "https://cpd.example.gov.uk");

        Assert.DoesNotContain("Stop getting emails", rendered.Body);
    }

    [Fact]
    public void PlaceholderNames_MatchIgnoringCaseAndInnerSpace()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "{{ pagetitle }}",
            Values(("PageTitle", "Exclusions")), null);

        Assert.Equal("Exclusions", rendered.Body);
    }

    [Fact]
    public void AnUnsuppliedPlaceholder_RendersAsAGap_NotRawSyntax()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "Before {{PageTitle}} after", Values(), null);

        Assert.DoesNotContain("{{", rendered.Body);
        Assert.Equal("Before  after", rendered.Body);
    }

    [Fact]
    public void APlaceholderFromAnotherTrigger_RendersAsAGap()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "{{ListName}}",
            Values(("ListName", "Some list")), null);

        Assert.Equal(string.Empty, rendered.Body);
    }

    [Fact]
    public void NotifyStyleParentheses_AreLeftAlone()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "((page title)) unchanged", Values(), null);

        Assert.Equal("((page title)) unchanged", rendered.Body);
    }

    public static IEnumerable<object[]> MaliciousPageTitles => new List<object[]>
    {
        new object[] { "Results [x](https://evil.example)" },
        new object[] { "![i](https://evil.example/x.png)" },
        new object[] { "<https://evil.example>" },
        new object[] { "*b*" },
        new object[] { "_i_" },
        new object[] { "`c`" },
        new object[] { "# h" },
        new object[] { "- l" },
        new object[] { "+ l" },
        new object[] { "1. l" },
        new object[] { "> q" },
        new object[] { "---" },
        new object[] { "| a |" },
        new object[] { "~~s~~" },
        new object[] { "^ inset" },
        new object[] { "a\nb" },
        new object[] { @"\[x\](y)" }
    };

    [Theory]
    [MemberData(nameof(MaliciousPageTitles))]
    public void AMaliciousPageTitle_CannotCarryALink(string title)
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "Updated: {{PageTitle}}",
            Values(("PageTitle", title)), null);

        Assert.DoesNotContain("](https://evil.example", rendered.Body);
        Assert.False(HasUnescaped(rendered.Body, '['), $"Unescaped '[' in: {rendered.Body}");
        Assert.False(HasUnescaped(rendered.Body, '('), $"Unescaped '(' in: {rendered.Body}");
        Assert.False(HasUnescaped(rendered.Body, '\\'), $"Unescaped backslash in: {rendered.Body}");
    }

    // True when `ch` appears anywhere in `text` outside an escape pair (a backslash and the character
    // it takes with it). Looking back one character instead would call the second backslash of an
    // escaped backslash "escaped", and so could not tell whether backslash itself is escaped.
    private static bool HasUnescaped(string text, char ch)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                if (ch == '\\' && i + 1 >= text.Length) return true;
                i++;
                continue;
            }

            if (text[i] == ch) return true;
        }
        return false;
    }

    [Fact]
    public void SubjectValues_AreNotBackslashEscaped()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "{{PageTitle}} has been updated", "x",
            Values(("PageTitle", "Key stage 4 (June 2026) results")), null);

        Assert.Equal("Key stage 4 (June 2026) results has been updated", rendered.Subject);
    }

    [Fact]
    public void SubjectValues_HaveLineBreaksAndControlCharactersRemoved()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "{{PageTitle}}", "x",
            Values(("PageTitle", "Line one\nLine\ttwo")), null);

        Assert.DoesNotContain('\n', rendered.Subject);
        Assert.DoesNotContain('\t', rendered.Subject);
    }

    [Fact]
    public void UrlValues_AreInsertedUnescaped_WhenOnTheConfiguredHost()
    {
        const string baseUrl = "https://cpd.example.gov.uk/";
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "{{PageUrl}}",
            Values(("PageUrl", "https://cpd.example.gov.uk/guidance/ks4-results")), baseUrl);

        Assert.Equal("https://cpd.example.gov.uk/guidance/ks4-results", rendered.Body);
    }

    public static IEnumerable<object[]> RejectedUrls => new List<object[]>
    {
        new object[] { "https://evil.example/x" },
        new object[] { "http://cpd.example.gov.uk/x" },
        new object[] { "https://cpd.example.gov.uk:8443/x" },
        new object[] { "//evil.example/x" },
        new object[] { "javascript:alert(1)" },
        new object[] { "https://cpd.example.gov.uk/x)[y](https://evil.example" }
    };

    [Theory]
    [MemberData(nameof(RejectedUrls))]
    public void AUrlOnAnotherHost_IsRejectedBeforeSend(string url)
    {
        const string baseUrl = "https://cpd.example.gov.uk/";
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "[a]({{PageUrl}}) [b]({{UnsubscribeUrl}})",
            Values(("PageUrl", url), ("UnsubscribeUrl", UnsubscribeLink)), baseUrl);

        Assert.Equal(["PageUrl"], rendered.RejectedLinks);
        Assert.False(rendered.IsSendable);
        Assert.DoesNotContain("evil.example", rendered.Body);
    }

    [Fact]
    public void WithNoBaseConfigured_OnlyRootRelativePathsAreAllowed()
    {
        var relative = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "[a]({{PageUrl}}) [b]({{UnsubscribeUrl}})",
            Values(("PageUrl", "/guidance/ks4-results"), ("UnsubscribeUrl", "/notifications/unsubscribe/tok")), null);
        Assert.True(relative.IsSendable);
        Assert.Equal("[a](/guidance/ks4-results) [b](/notifications/unsubscribe/tok)", relative.Body);

        var absolute = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "[a]({{PageUrl}}) [b]({{UnsubscribeUrl}})",
            Values(("PageUrl", "https://cpd.example.gov.uk/guidance/ks4-results"), ("UnsubscribeUrl", "/notifications/unsubscribe/tok")), null);
        Assert.False(absolute.IsSendable);
    }

    // ── Fallback syntax: {{Name|fallback}} ─────────────────────────────────

    [Fact]
    public void FallbackIsUsedWhenTheValueIsBlank()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "Hello {{FirstName|there}},",
            Values(("FirstName", "  ")), null);

        Assert.Equal("Hello there,", rendered.Body);
    }

    [Fact]
    public void ValueWinsOverTheFallback()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "Hello {{FirstName|there}},",
            Values(("FirstName", "Zebedee")), null);

        Assert.Equal("Hello Zebedee,", rendered.Body);
    }

    [Fact]
    public void NoFallback_BlankIsEmpty()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "Hello {{FirstName}},",
            Values(("FirstName", null)), null);

        Assert.Equal("Hello ,", rendered.Body);
    }

    [Fact]
    public void FallbackTextIsEscaped()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "Hello {{FirstName|*there*}},",
            Values(("FirstName", null)), null);

        Assert.DoesNotContain("*there*", rendered.Body);
    }

    [Fact]
    public void PlaceholdersIn_ReturnsTheNameWithoutTheFallback()
    {
        var names = EmailTemplateRenderer.PlaceholdersIn("Hello {{FirstName|there}}, see {{ConfirmUrl}}");

        Assert.Equal(["FirstName", "ConfirmUrl"], names);
    }

    [Theory]
    [InlineData(EmailTemplateTriggers.PagePublished)]
    [InlineData(EmailTemplateTriggers.PageFollowWelcome)]
    public void FooterTemplateWithABlankUnsubscribeLink_IsNotSendable(string trigger)
    {
        var rendered = EmailTemplateRenderer.Render(
            trigger, "x", "See {{PageTitle}}.", Values(("PageTitle", "Exclusions"), ("UnsubscribeUrl", "  ")),
            "https://cpd.example.gov.uk");

        Assert.False(rendered.IsSendable);
        Assert.Contains("UnsubscribeUrl", rendered.RejectedLinks);
    }

    [Theory]
    [InlineData(EmailTemplateTriggers.PagePublished)]
    [InlineData(EmailTemplateTriggers.PageFollowWelcome)]
    public void FooterTemplateWithNoUnsubscribeValue_IsNotSendable(string trigger)
    {
        var rendered = EmailTemplateRenderer.Render(
            trigger, "x", "See {{PageTitle}}.", Values(("PageTitle", "Exclusions")), "https://cpd.example.gov.uk");

        Assert.False(rendered.IsSendable);
    }

    [Fact]
    public void TheUnsubscribeValueKey_IsLookedUpIgnoringCase()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PagePublished, "x", "See {{PageTitle}}.",
            Values(("PageTitle", "Exclusions"), ("unsubscribeurl", UnsubscribeLink)), "https://cpd.example.gov.uk");

        Assert.True(rendered.IsSendable);
        Assert.EndsWith("(" + UnsubscribeLink + ")", rendered.Body);
    }

    [Fact]
    public void ATriggerWithNoFooter_StaysSendableWithNoUnsubscribeValue()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListSignupConfirmation, "x", "[Go]({{ConfirmUrl}})",
            Values(("ConfirmUrl", "https://cpd.example.gov.uk/c")), "https://cpd.example.gov.uk");

        Assert.True(rendered.IsSendable);
    }

    [Fact]
    public void ListJoined_WithoutUnsubscribePlaceholder_AddsTheLeaveFooter()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListJoined, "x", "You joined {{ListName}}.",
            Values(("ListName", "Updates"), ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.Equal(
            "You joined Updates.\n\n[Leave this mailing list](" + UnsubscribeLink + ")",
            rendered.Body);
    }

    [Fact]
    public void MarkdownPlaceholder_IsInsertedUnescaped()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageDigest, "Changed", "{{DigestItems}}\n\n[Stop]({{UnsubscribeUrl}})",
            Values(("DigestItems", "* [Exclusions](https://cpd.example.gov.uk/a) (changed 4 March 2026)"),
                ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.StartsWith("* [Exclusions](https://cpd.example.gov.uk/a) (changed 4 March 2026)", rendered.Body);
        Assert.Empty(rendered.RejectedLinks);
    }

    [Fact]
    public void MarkdownPlaceholder_InSubject_IsRefusedByTheValidator()
    {
        var errors = EmailTemplateValidator.Validate(
            EmailTemplateTriggers.PageDigest, "Pages: {{DigestItems}}", "{{DigestItems}}", forPublish: false);

        var error = Assert.Single(errors, e => e.Field == "Subject");
        Assert.Contains("{{DigestItems}}", error.Message);
    }

    [Fact]
    public void PageDigest_WithoutUnsubscribePlaceholder_AddsThePagesFooter()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageDigest, "Changed", "{{DigestItems}}",
            Values(("DigestItems", "* one"), ("UnsubscribeUrl", UnsubscribeLink)),
            "https://cpd.example.gov.uk");

        Assert.Equal(
            "* one\n\n[Stop getting emails about the pages you follow](" + UnsubscribeLink + ")",
            rendered.Body);
    }

    [Fact]
    public void ListJoined_WithNoUnsubscribeValue_IsNotSendable()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.ListJoined, "x", "You joined {{ListName}}.",
            Values(("ListName", "Updates"), ("UnsubscribeUrl", "  ")),
            "https://cpd.example.gov.uk");

        Assert.False(rendered.IsSendable);
        Assert.Contains("UnsubscribeUrl", rendered.RejectedLinks);
    }

    [Fact]
    public void PageDigest_WithNoUnsubscribeValue_IsNotSendable()
    {
        var rendered = EmailTemplateRenderer.Render(
            EmailTemplateTriggers.PageDigest, "Changed", "{{DigestItems}}",
            Values(("DigestItems", "* one")), "https://cpd.example.gov.uk");
        Assert.False(rendered.IsSendable);
        Assert.Contains("UnsubscribeUrl", rendered.RejectedLinks);
    }
}
