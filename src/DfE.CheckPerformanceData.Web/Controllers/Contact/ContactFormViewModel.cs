using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Web.Controllers;

public sealed class ContactFormViewModel
{
    /// <summary>The name of the honeypot input. People cannot see it. Bots fill it in.</summary>
    public const string HoneypotField = "website";

    /// <summary>The name of the file input.</summary>
    public const string AttachmentsField = "attachments";

    public required ContactFormDefinition Definition { get; init; }

    /// <summary>The values to show in the inputs, by input name.</summary>
    public IReadOnlyDictionary<string, string[]> Values { get; init; } = new Dictionary<string, string[]>();

    public IReadOnlyList<ContactFormError> Errors { get; init; } = [];

    public bool IsSignedIn { get; init; }

    /// <summary>Safe local return target for the Back link.</summary>
    public string? ReturnUrl { get; set; }

    public bool HasHighlightContent { get; init; }

    public int MaxFiles { get; init; }

    public long MaxFileBytes { get; init; }

    public IReadOnlyList<string> AllowedExtensions { get; init; } = [];

    public string Value(string name) =>
        Values.TryGetValue(name, out var values) && values.Length > 0 ? values[0] ?? string.Empty : string.Empty;

    public bool IsSelected(string name, string optionValue) =>
        Values.TryGetValue(name, out var values) && values.Contains(optionValue, StringComparer.Ordinal);

    public string? ErrorFor(string fieldId) =>
        Errors.FirstOrDefault(e => e.FieldId == fieldId
            || e.FieldId == fieldId + ContactFormEvaluator.DaySuffix)?.Message;
}

/// <summary>The model of the field partial: the form and one of its fields.</summary>
public sealed record ContactFieldView(ContactFormViewModel Form, ContactFormField Field, bool Nested);
