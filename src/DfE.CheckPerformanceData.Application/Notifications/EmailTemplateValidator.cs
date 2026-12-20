namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Checks a draft's subject and body against the placeholders its trigger allows, before it is
/// saved (loosely) or published (strictly — every required placeholder must be present). Trigger-
/// aware, so it can tell "unknown everywhere" from "valid, just not for this email".
/// </summary>
public static class EmailTemplateValidator
{
    public const int SubjectMaxLength = 500;
    public const int FallbackMaxLength = 50;

    public static IReadOnlyList<TemplateValidationError> Validate(
        string trigger, string? subject, string? body, bool forPublish)
    {
        var errors = new List<TemplateValidationError>();
        var definition = EmailTemplateCatalogue.ForTrigger(trigger);
        var ownNames = definition?.Placeholders.Select(p => p.Name).ToList() ?? [];
        var exampleName = definition?.Placeholders.FirstOrDefault()?.Name ?? "PageTitle";

        if (string.IsNullOrWhiteSpace(subject))
        {
            errors.Add(new TemplateValidationError("Subject", "Enter a subject"));
        }
        else if (subject.Length > SubjectMaxLength)
        {
            errors.Add(new TemplateValidationError("Subject", $"Subject must be {SubjectMaxLength} characters or fewer"));
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            errors.Add(new TemplateValidationError("Body", "Enter the email"));
        }

        ValidateField("Subject", subject ?? string.Empty, definition, ownNames, exampleName, errors);
        ValidateField("Body", body ?? string.Empty, definition, ownNames, exampleName, errors);

        if (forPublish)
        {
            // The body only: a subject is plain text, so a required link placed there is not a link
            // the recipient can click, and must not count as present.
            var present = EmailTemplateRenderer.PlaceholdersIn(body ?? string.Empty)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var placeholder in definition?.Placeholders ?? [])
            {
                if (!placeholder.RequiredToPublish) continue;
                if (present.Contains(placeholder.Name)) continue;

                errors.Add(new TemplateValidationError(
                    "Body", placeholder.RequiredMessage ?? $"The email must include {{{{{placeholder.Name}}}}}"));
            }

            RequireFallbackForAlwaysBlank("Subject", subject ?? string.Empty, definition, errors);
            RequireFallbackForAlwaysBlank("Body", body ?? string.Empty, definition, errors);
        }

        return errors;
    }

    // A text placeholder the catalogue gives no sample value is one the service never fills in for
    // this email (the names on the list confirmation, for example). Without a fallback it always
    // renders blank, and a published email would read "Dear ,". A draft may still hold one.
    private static void RequireFallbackForAlwaysBlank(
        string field, string text, EmailTriggerDefinition? definition, List<TemplateValidationError> errors)
    {
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, fallback) in EmailTemplateRenderer.PlaceholderTokensIn(text))
        {
            if (!string.IsNullOrWhiteSpace(fallback)) continue;

            var placeholder = definition?.Placeholders
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (placeholder is not { Kind: PlaceholderKind.Text, SampleValue: "" }) continue;
            if (!reported.Add(placeholder.Name)) continue;

            errors.Add(new TemplateValidationError(
                field,
                $"{{{{{placeholder.Name}}}}} is always blank in this email. " +
                $"Add a fallback such as {{{{{placeholder.Name}|there}}}}"));
        }
    }

    private static void ValidateField(
        string field, string text, EmailTriggerDefinition? definition, List<string> ownNames,
        string exampleName, List<TemplateValidationError> errors)
    {
        foreach (var notifyName in EmailTemplateRenderer.NotifyStylePlaceholdersIn(text)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(new TemplateValidationError(
                field,
                $"(({notifyName})) is a GOV.UK Notify placeholder and will not be filled in. " +
                $"Use double curly brackets instead, for example {{{{{exampleName}}}}}"));
        }

        if (EmailTemplateRenderer.HasStrayBraces(text))
        {
            errors.Add(new TemplateValidationError(
                field, $"Use exactly two curly brackets on each side of a placeholder, for example {{{{{exampleName}}}}}"));
        }

        if (EmailTemplateRenderer.HasUnnamedPlaceholder(text))
        {
            errors.Add(new TemplateValidationError(
                field, $"A placeholder needs a name between the curly brackets, for example {{{{{exampleName}}}}}"));
        }

        var validList = FormatList(ownNames);

        foreach (var name in EmailTemplateRenderer.PlaceholdersIn(text))
        {
            if (ownNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            {
                // GOV.UK Notify strips links from the subject, so a link placeholder put there
                // would silently vanish from the sent email rather than doing what it looks like.
                if (field == "Subject" &&
                    definition?.Placeholders.FirstOrDefault(
                        p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Kind
                    == PlaceholderKind.Url)
                {
                    errors.Add(new TemplateValidationError(
                        field,
                        $"{{{{{name}}}}} is a link and cannot go in the subject. Put it in the email instead"));
                }

                // The service builds a Markdown block itself, and a subject is one line of plain
                // text, so a block put there would be flattened into a mess.
                if (field == "Subject" &&
                    definition?.Placeholders.FirstOrDefault(
                        p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Kind
                    == PlaceholderKind.Markdown)
                {
                    errors.Add(new TemplateValidationError(
                        field,
                        $"{{{{{name}}}}} is a list and cannot go in the subject. Put it in the email instead"));
                }

                continue;
            }

            var offeredBy = EmailTemplateCatalogue.TriggersOffering(name);
            if (offeredBy.Count > 0)
            {
                errors.Add(new TemplateValidationError(
                    field,
                    $"{{{{{name}}}}} can only be used in emails for: {string.Join(" or ", offeredBy)}. " +
                    $"This email can use {validList}"));
            }
            else
            {
                errors.Add(new TemplateValidationError(
                    field, $"{{{{{name}}}}} is not a placeholder. This email can use {validList}"));
            }
        }

        // A link in the subject already has its own, clearer error above.
        foreach (var name in field == "Subject" ? [] : EmailTemplateRenderer.MisplacedLinkPlaceholders(text, definition))
        {
            errors.Add(new TemplateValidationError(
                field,
                $"{{{{{name}}}}} must be the whole address of a link, like [words for the link]({{{{{name}}}}}), " +
                $"or stand apart in a sentence, for example: To stop these emails, go to {{{{{name}}}}}. Do not join it to a web address or other characters, " +
                "because it is a private link for the person who gets the email"));
        }

        foreach (var name in field == "Subject" ? [] : EmailTemplateRenderer.PlaceholdersInsideLinkAddresses(text, definition))
        {
            errors.Add(new TemplateValidationError(
                field,
                $"{{{{{name}}}}} cannot go inside the address of a link, because the address could belong to another site. " +
                "Put it in the words of the email instead"));
        }

        ValidateFallbacks(field, text, definition, errors);
    }

    // A fallback beside a known placeholder: rejected on a list (never shown), on a link (Notify's own sanitiser and the
    // link guard have nothing to check a free-text fallback against, and "the link, or else some
    // words" is not a link a person can click) or over length.
    private static void ValidateFallbacks(
        string field, string text, EmailTriggerDefinition? definition, List<TemplateValidationError> errors)
    {
        foreach (var (name, fallback) in EmailTemplateRenderer.PlaceholderTokensIn(text))
        {
            if (fallback is null) continue;

            var placeholder = definition?.Placeholders
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (placeholder is null) continue;

            if (placeholder.Kind == PlaceholderKind.Url)
            {
                errors.Add(new TemplateValidationError(
                    field, $"{{{{{placeholder.Name}}}}} is a link, so it cannot have a fallback"));
                continue;
            }

            // The service builds a list itself and leaves it out when there is nothing to list, so
            // a fallback beside one would never be shown.
            if (placeholder.Kind == PlaceholderKind.Markdown)
            {
                errors.Add(new TemplateValidationError(
                    field, $"{{{{{placeholder.Name}}}}} is a list, so it cannot have a fallback"));
                continue;
            }

            if (fallback.Length > FallbackMaxLength)
            {
                errors.Add(new TemplateValidationError(
                    field, $"The fallback after | must be {FallbackMaxLength} characters or fewer"));
            }
        }
    }

    // "{{A}}, {{B}}, {{C}} and {{D}}" — GDS style, no Oxford comma.
    private static string FormatList(IReadOnlyList<string> names)
    {
        var wrapped = names.Select(n => $"{{{{{n}}}}}").ToList();
        return wrapped.Count switch
        {
            0 => string.Empty,
            1 => wrapped[0],
            _ => string.Join(", ", wrapped.Take(wrapped.Count - 1)) + " and " + wrapped[^1]
        };
    }
}
