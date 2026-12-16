namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Everything the email-template admin area and the renderer need to know about what emails this
/// service can send: the triggers, their placeholders, and the templates seeded at startup.
/// </summary>
public static class EmailTemplateCatalogue
{
    public const string ListSignupConfirmationKey = "list-signup-confirmation";
    public const string PageFollowConfirmationKey = "page-follow-confirmation";
    public const string PageFollowWelcomeKey = "page-follow-welcome";
    public const string ListWelcomeKey = "list-welcome";
    public const string DigestDailyKey = "digest-daily";
    public const string DigestWeeklyKey = "digest-weekly";

    public static IReadOnlyList<EmailTriggerDefinition> Triggers { get; } =
    [
        new EmailTriggerDefinition(
            EmailTemplateTriggers.PagePublished,
            "A page is published and its followers are notified",
            "Sent to everyone following a page when an editor chooses Publish and notify.",
            [
                new TemplatePlaceholder(
                    "PageTitle", "The title of the page that changed", PlaceholderKind.Text,
                    "Key stage 4 performance tables: what has changed"),
                new TemplatePlaceholder(
                    "PageUrl", "A link to the page", PlaceholderKind.Url,
                    "/guidance/key-stage-4-performance-tables"),
                new TemplatePlaceholder(
                    "ManageUrl", "A link to the person's email preferences", PlaceholderKind.Url,
                    PageChangedEmailValues.PreviewLinkPath),
                new TemplatePlaceholder(
                    "UnsubscribeUrl",
                    "A link that stops emails about this page. Optional: when the email does not use it, the service adds a link at the end",
                    PlaceholderKind.Url, PageChangedEmailValues.PreviewLinkPath)
            ]),
        new EmailTriggerDefinition(
            EmailTemplateTriggers.ListSignupConfirmation,
            "Someone asks to join a mailing list and must confirm their address",
            "Sent once, straight after someone signs up. Nothing else is sent until they confirm.",
            [
                new TemplatePlaceholder(
                    "ListName", "The name of the mailing list", PlaceholderKind.Text,
                    "Key stage 4 checking window updates"),
                new TemplatePlaceholder(
                    "ConfirmUrl", "The link that confirms their address", PlaceholderKind.Url,
                    "/notifications/confirm/sample", RequiredToPublish: true)
                {
                    RequiredMessage = "The email must include {{ConfirmUrl}} so people can confirm their email address"
                },
                new TemplatePlaceholder(
                    "FirstName", "Always blank at the moment, because a name typed on the public sign-up form is never used in this email. Add a fallback such as {{FirstName|there}}", PlaceholderKind.Text, ""),
                new TemplatePlaceholder(
                    "LastName", "Always blank at the moment, because a name typed on the public sign-up form is never used in this email. Add a fallback such as {{LastName|there}}", PlaceholderKind.Text, "")
            ]),
        new EmailTriggerDefinition(
            EmailTemplateTriggers.PageFollowConfirmation,
            "Someone who is not signed in asks to follow a page and must confirm their address",
            "Sent once, straight after someone asks. Nothing else is sent until they confirm.",
            [
                new TemplatePlaceholder(
                    "PageTitle", "The title of the page they asked to follow", PlaceholderKind.Text,
                    "Key stage 4 performance tables: what has changed"),
                new TemplatePlaceholder(
                    "ConfirmUrl", "The link that confirms their address", PlaceholderKind.Url,
                    "/notifications/confirm/sample", RequiredToPublish: true)
                {
                    RequiredMessage = "The email must include {{ConfirmUrl}} so people can confirm their email address"
                }
            ]),
        new EmailTriggerDefinition(
            EmailTemplateTriggers.PageFollowWelcome,
            "Someone who is signed in starts following a page",
            "Sent once, when a signed-in person starts following a page. Not sent if they already follow it.",
            [
                new TemplatePlaceholder(
                    "PageTitle", "The title of the page they now follow", PlaceholderKind.Text,
                    "Key stage 4 performance tables: what has changed"),
                new TemplatePlaceholder(
                    "PageUrl", "A link to the page", PlaceholderKind.Url,
                    "/guidance/key-stage-4-performance-tables"),
                new TemplatePlaceholder(
                    "UnsubscribeUrl",
                    "A link that stops emails about this page. Optional: when the email does not use it, the service adds a link at the end",
                    PlaceholderKind.Url, PageChangedEmailValues.PreviewLinkPath)
            ]),
        new EmailTriggerDefinition(
            EmailTemplateTriggers.ListJoined,
            "Someone joins a mailing list",
            "Sent once, when a person's own new membership of a mailing list starts. Not sent if they already belong to it.",
            [
                new TemplatePlaceholder(
                    "ListName", "The name of the mailing list they joined", PlaceholderKind.Text,
                    "Key stage 4 checking window updates"),
                new TemplatePlaceholder(
                    "FirstName", "The person's first name, when the service has it. Add a fallback such as {{FirstName|there}}", PlaceholderKind.Text, "Sam"),
                new TemplatePlaceholder(
                    "LastName", "The person's last name, when the service has it. Add a fallback such as {{LastName|there}}", PlaceholderKind.Text, "Taylor"),
                new TemplatePlaceholder(
                    "ManageUrl", "A link to the person's email preferences", PlaceholderKind.Url,
                    PageChangedEmailValues.PreviewLinkPath),
                new TemplatePlaceholder(
                    "UnsubscribeUrl",
                    "A link that leaves this mailing list. Optional: when the email does not use it, the service adds a link at the end",
                    PlaceholderKind.Url, PageChangedEmailValues.PreviewLinkPath)
            ]),
        new EmailTriggerDefinition(
            EmailTemplateTriggers.PageDigest,
            "A summary of the pages a person follows that changed",
            "Sent once a day or once a week to people who chose a summary instead of an email each time a page changes.",
            [
                new TemplatePlaceholder(
                    "DigestItems", "The list of pages that changed, with a link and the date for each", PlaceholderKind.Markdown,
                    "* [Key stage 4 performance tables: what has changed](/guidance/key-stage-4-performance-tables) (changed 4 March 2026)",
                    RequiredToPublish: true)
                {
                    RequiredMessage = "The email must include {{DigestItems}} so people can see which pages changed"
                },
                new TemplatePlaceholder(
                    "ManageUrl", "A link to the person's email preferences", PlaceholderKind.Url,
                    PageChangedEmailValues.PreviewLinkPath),
                new TemplatePlaceholder(
                    "UnsubscribeUrl",
                    "A link that stops emails about every page the person follows. Optional: when the email does not use it, the service adds a link at the end",
                    PlaceholderKind.Url, PageChangedEmailValues.PreviewLinkPath)
            ])
    ];

    public static EmailTriggerDefinition? ForTrigger(string trigger) =>
        Triggers.FirstOrDefault(t => string.Equals(t.Trigger, trigger, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<SystemEmailTemplate> SystemTemplates { get; } =
    [
        new SystemEmailTemplate(
            IPagePublishNotifier.PageChangedTemplateKey,
            "Page changed",
            "Tells people following a page that it has been updated.",
            EmailTemplateTriggers.PagePublished,
            "{{PageTitle}} has been updated",
            """
            # {{PageTitle}} has been updated

            A page you follow on Check performance data has changed.

            [Read the updated page]({{PageUrl}})

            You are getting this email because you asked to be told when this page changes.

            ---

            ^ [Manage your email updates]({{ManageUrl}}) or [stop getting emails about this page]({{UnsubscribeUrl}}).
            """),
        new SystemEmailTemplate(
            ListSignupConfirmationKey,
            "Mailing list confirmation",
            "Asks someone who signed up to a mailing list to confirm their email address.",
            EmailTemplateTriggers.ListSignupConfirmation,
            "Confirm you want updates about {{ListName}}",
            """
            # Confirm your email address

            Someone asked for this email address to get updates about {{ListName}} from Check performance data.

            [Confirm your email address]({{ConfirmUrl}})

            If you did not ask for these updates, you can ignore this email. We will not send you anything unless you confirm.

            If the link does not work, sign up again to get a new one.
            """),
        new SystemEmailTemplate(
            PageFollowConfirmationKey,
            "Page follow confirmation",
            "Asks someone who is not signed in, and who asked to follow a page, to confirm their email address.",
            EmailTemplateTriggers.PageFollowConfirmation,
            "Confirm you want emails about {{PageTitle}}",
            """
            # Confirm your email address

            Someone asked for this email address to get an email from Check performance data when {{PageTitle}} changes.

            [Confirm your email address]({{ConfirmUrl}})

            If you did not ask for these emails, you can ignore this email. We will not send you anything unless you confirm.

            If the link does not work, ask again from the page to get a new one.
            """),
        new SystemEmailTemplate(
            PageFollowWelcomeKey,
            "Page follow welcome",
            "Tells a signed-in person that they now follow a page, and how to stop.",
            EmailTemplateTriggers.PageFollowWelcome,
            "You are now following {{PageTitle}}",
            """
            # You are now following {{PageTitle}}

            You will get an email from Check performance data when this page is updated.

            [Read the page]({{PageUrl}})

            ---

            ^ [Stop getting emails about this page]({{UnsubscribeUrl}})
            """),
        new SystemEmailTemplate(
            ListWelcomeKey,
            "List welcome",
            "Tells a person that they have joined a mailing list, and how to leave it.",
            EmailTemplateTriggers.ListJoined,
            "You have joined {{ListName}}",
            """
            # You have joined {{ListName}}

            Hello {{FirstName|there}},

            You will get emails from Check performance data about {{ListName}}.

            ---

            ^ [Manage your email updates]({{ManageUrl}}) or [leave this mailing list]({{UnsubscribeUrl}}).
            """),
        new SystemEmailTemplate(
            DigestDailyKey,
            "Daily digest",
            "Lists the pages a person follows that changed since their last daily summary.",
            EmailTemplateTriggers.PageDigest,
            "Pages you follow that changed since your last summary",
            """
            # Pages you follow that changed since your last summary

            These pages on Check performance data have changed.

            {{DigestItems}}

            You are getting this email because you asked for a daily summary of changes to the pages you follow.

            ---

            ^ [Manage your email updates]({{ManageUrl}}) or [stop getting emails about the pages you follow]({{UnsubscribeUrl}}).
            """),
        new SystemEmailTemplate(
            DigestWeeklyKey,
            "Weekly digest",
            "Lists the pages a person follows that changed in the last week.",
            EmailTemplateTriggers.PageDigest,
            "Pages you follow that changed this week",
            """
            # Pages you follow that changed this week

            These pages on Check performance data have changed.

            {{DigestItems}}

            You are getting this email because you asked for a weekly summary of changes to the pages you follow.

            ---

            ^ [Manage your email updates]({{ManageUrl}}) or [stop getting emails about the pages you follow]({{UnsubscribeUrl}}).
            """)
    ];

    /// <summary>
    /// Every placeholder name across all triggers, mapped to the trigger labels it IS valid for.
    /// Used to build the "this placeholder belongs to a different kind of email" message.
    /// </summary>
    public static IReadOnlyList<string> TriggersOffering(string placeholderName) =>
        Triggers
            .Where(t => t.Placeholders.Any(p => string.Equals(p.Name, placeholderName, StringComparison.OrdinalIgnoreCase)))
            .Select(t => t.Label)
            .ToList();

    /// <summary>
    /// Sample values for every placeholder a trigger offers, for the preview pane and for test
    /// sends. URL samples are made absolute against <paramref name="linkBaseUrl"/> so they
    /// pass <see cref="EmailLinkGuard"/> exactly as a real render would.
    /// </summary>
    public static Dictionary<string, string?> SampleValues(string trigger, string? linkBaseUrl)
    {
        var definition = ForTrigger(trigger);
        if (definition is null) return [];

        return definition.Placeholders.ToDictionary(
            p => p.Name,
            string? (p) => p.Kind == PlaceholderKind.Markdown
                ? SampleMarkdown(p.SampleValue, linkBaseUrl)
                : p.Kind == PlaceholderKind.Url
                ? EmailLinkGuard.Absolute(p.SampleValue, linkBaseUrl)
                : p.SampleValue);
    }

    // The sample list holds root-relative links; made absolute so a preview shows what a real send would.
    private static string SampleMarkdown(string sample, string? linkBaseUrl) =>
        string.IsNullOrWhiteSpace(linkBaseUrl)
            ? sample
            : sample.Replace("](/", "](" + linkBaseUrl.TrimEnd('/') + "/", StringComparison.Ordinal);
}
