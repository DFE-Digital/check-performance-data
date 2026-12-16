namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>
/// Checks that a Contact us form definition is complete, so that a broken file fails a test and
/// not a user. It returns one line for each problem.
/// </summary>
public static class ContactFormDefinitionValidator
{
    private static readonly ContactFieldRole[] RequiredRoles =
    [
        ContactFieldRole.RequesterEmail,
        ContactFieldRole.RequesterName,
        ContactFieldRole.QueryType,
        ContactFieldRole.Subject,
        ContactFieldRole.Description,
    ];

    // Names that the page uses for its own inputs.
    private static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "website", "attachments", "ReturnUrl", "__RequestVerificationToken",
    };

    public static IReadOnlyList<string> Validate(ContactFormDefinition definition, ContactFormSettings settings)
    {
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var allFields = Flatten(definition.Fields).ToList();

        foreach (var field in allFields)
        {
            if (string.IsNullOrWhiteSpace(field.Id))
            {
                problems.Add("A field has no id.");
                continue;
            }

            if (!ids.Add(field.Id))
                problems.Add($"The id '{field.Id}' is not unique.");
            if (ReservedIds.Contains(field.Id))
                problems.Add($"The id '{field.Id}' is reserved for the page.");

            CheckField(field, settings, problems);
        }

        foreach (var field in allFields.Where(f => f.HiddenWhen is not null))
        {
            if (!ids.Contains(field.HiddenWhen!.Field))
                problems.Add($"'{field.Id}': hiddenWhen names the unknown field '{field.HiddenWhen.Field}'.");
        }

        foreach (var role in RequiredRoles)
        {
            var top = definition.Fields.Where(f => f.Role == role).ToList();
            if (top.Count != 1)
                problems.Add($"The form needs one top-level field with the role {role}. It has {top.Count}.");
            else if (!top[0].Required)
                problems.Add($"'{top[0].Id}': the field with the role {role} must be required.");
        }

        if (allFields.Count(f => f.Role != ContactFieldRole.None) != RequiredRoles.Length)
            problems.Add("Only the top-level fields can have a role, and each role only once.");

        foreach (var fixedAnswer in definition.FixedAnswers)
        {
            if (!settings.ZendeskFieldIds.ContainsKey(fixedAnswer.ZendeskField))
                problems.Add($"Fixed answer: the Zendesk field key '{fixedAnswer.ZendeskField}' has no id in {ContactFormSettings.SectionName}:ZendeskFieldIds.");
        }

        return problems;
    }

    private static void CheckField(ContactFormField field, ContactFormSettings settings, List<string> problems)
    {
        if (field.Type == ContactFieldType.Message)
        {
            if (string.IsNullOrWhiteSpace(field.Text))
                problems.Add($"'{field.Id}': a message needs text.");
            if (field.BlocksSubmission && string.IsNullOrWhiteSpace(field.BlockedError))
                problems.Add($"'{field.Id}': a message that blocks the form needs a blockedError.");
            if (!string.IsNullOrEmpty(field.LinkHref) && !field.LinkHref.StartsWith("https://", StringComparison.Ordinal))
                problems.Add($"'{field.Id}': a message link must use https.");
            return;
        }

        if (string.IsNullOrWhiteSpace(field.Label))
            problems.Add($"'{field.Id}': the field has no label.");
        if (string.IsNullOrWhiteSpace(field.ErrorLabel))
            problems.Add($"'{field.Id}': the field has no errorLabel.");

        if (field.Type is ContactFieldType.Text or ContactFieldType.TextArea or ContactFieldType.Email or ContactFieldType.Integer
            && field.MaxLength is not > 0)
            problems.Add($"'{field.Id}': the field needs a maxLength.");

        if (field.Type is ContactFieldType.Radios or ContactFieldType.Checkboxes && field.Options.Count == 0)
            problems.Add($"'{field.Id}': the field has no options.");

        if (field.Type is not (ContactFieldType.Radios or ContactFieldType.Checkboxes) && field.Options.Count > 0)
            problems.Add($"'{field.Id}': only radios and checkboxes can have options.");

        if (field.Options.Where(o => o.IsAvailable).GroupBy(o => o.Value).Any(g => g.Count() > 1))
            problems.Add($"'{field.Id}': two options have the same value.");

        if (field.Role == ContactFieldRole.None && string.IsNullOrWhiteSpace(field.ZendeskField))
            problems.Add($"'{field.Id}': the field has no zendeskField and no role, so its answer goes nowhere.");

        if (!string.IsNullOrWhiteSpace(field.ZendeskField) && !settings.ZendeskFieldIds.ContainsKey(field.ZendeskField))
            problems.Add($"'{field.Id}': the Zendesk field key '{field.ZendeskField}' has no id in {ContactFormSettings.SectionName}:ZendeskFieldIds.");
    }

    /// <summary>Every field in the definition, in page order, with the fields of every option.</summary>
    public static IEnumerable<ContactFormField> Flatten(IEnumerable<ContactFormField> fields)
    {
        foreach (var field in fields)
        {
            yield return field;
            foreach (var child in field.Options.SelectMany(o => Flatten(o.Fields)))
                yield return child;
        }
    }
}
