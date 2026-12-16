namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>
/// The Contact us form: its fields, options and conditions. It is read from
/// <c>Web/Data/ContactForm/contact-form.json</c>, which ships in the image. Code reads a field by
/// its <see cref="ContactFieldRole"/> or <see cref="ContactPrefill"/>, never by its id.
/// </summary>
public sealed class ContactFormDefinition
{
    /// <summary>The fields that the form always shows, in page order.</summary>
    public List<ContactFormField> Fields { get; set; } = [];

    /// <summary>Ticket fields that every ticket gets, whatever the user answers.</summary>
    public List<ContactFixedAnswer> FixedAnswers { get; set; } = [];
}

public enum ContactFieldType
{
    Text,
    TextArea,
    Email,
    Integer,
    Date,
    Radios,
    Checkboxes,
    Checkbox,
    Message,
}

/// <summary>What the ticket builder does with a field, in addition to its Zendesk field.</summary>
public enum ContactFieldRole
{
    None,
    RequesterEmail,
    RequesterName,
    QueryType,
    Subject,
    Description,
}

/// <summary>The value that a signed-in user sees in a field before they change it.</summary>
public enum ContactPrefill
{
    None,
    UserEmail,
    UserName,
    OrganisationName,
    OrganisationUrn,
    OrganisationLaestab,
}

public sealed class ContactFormField
{
    /// <summary>The form input name. Unique in the definition.</summary>
    public string Id { get; set; } = string.Empty;

    public ContactFieldType Type { get; set; }

    public ContactFieldRole Role { get; set; }

    public ContactPrefill Prefill { get; set; }

    /// <summary>A key in <see cref="ContactFormSettings.ZendeskFieldIds"/>. Null for a field
    /// that goes to the ticket through its role only.</summary>
    public string? ZendeskField { get; set; }

    public string Label { get; set; } = string.Empty;

    public string? Hint { get; set; }

    /// <summary>The field in an error message, for example "the DfE number". The error text
    /// puts a capital letter on it when it starts a sentence.</summary>
    public string ErrorLabel { get; set; } = string.Empty;

    public bool Required { get; set; }

    public int? MaxLength { get; set; }

    public List<ContactFormOption> Options { get; set; } = [];

    /// <summary>The form hides this field when another field has a given value.</summary>
    public ContactFieldCondition? HiddenWhen { get; set; }

    // Message fields only.
    public string? Text { get; set; }
    public string? LinkText { get; set; }
    public string? LinkHref { get; set; }

    /// <summary>A message that stops the form. A submission that shows it creates no ticket.</summary>
    public bool BlocksSubmission { get; set; }

    /// <summary>The error that a blocked submission shows on the field above the message.</summary>
    public string? BlockedError { get; set; }
}

public sealed class ContactFormOption
{
    /// <summary>The Zendesk option value. An option without a value does not show
    /// (fail closed): its value is not known yet.</summary>
    public string Value { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    /// <summary>The fields that show when the user selects this option.</summary>
    public List<ContactFormField> Fields { get; set; } = [];

    public bool IsAvailable => !string.IsNullOrWhiteSpace(Value);
}

public sealed class ContactFieldCondition
{
    public string Field { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class ContactFixedAnswer
{
    public string ZendeskField { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
