using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Whether a mailing list's sign-up form asks for a first and last name. Stored as the name so a
/// new value does not renumber existing rows, the same convention as DigestCadence.
/// </summary>
public enum NameCollection
{
    None,
    Optional,
    Required
}

/// <summary>A name pair as it will be stored: trimmed, whitespace-collapsed, blank turned to null.</summary>
public sealed record SubscriberNames(string? First, string? Last)
{
    public static readonly SubscriberNames None = new(null, null);
}

public sealed record NameFieldError(string Field, string Message);

public sealed record NameValidationResult(SubscriberNames? Names, IReadOnlyList<NameFieldError> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Normalises and validates the names typed on a mailing-list sign-up form. A name goes into an
/// email sent to a stranger's inbox before anyone has proved anything, so the allow-list is
/// deliberately strict: Unicode letters, spaces, hyphens, apostrophes and full stops only — no
/// digits, no markup, nothing that reads as a URL. A full stop followed directly by two or more
/// letters is refused, because the name then reads as a domain.
/// </summary>
public static class SubscriberNameRules
{
    public const int MaxLength = 50;

    // A combining mark is allowed only straight after a letter or another mark, so an accent
    // typed as a separate character passes, but a mark cannot hide between other characters.
    // Characters that show nothing (the combining grapheme joiner, zero-width spaces and joiners,
    // the word joiner and the byte order mark) are refused, even after a letter.
    private static readonly Regex Allowed = new(
        @"^(?!.*[\u034F\u180B-\u180F\u200B-\u200F\u2060-\u2064\uFEFF])(?:\p{L}\p{M}*|[' ’.\-])+$",
        RegexOptions.Compiled);

    // A full stop followed directly by two or more letters reads as a domain, such as
    // "www.evil.example", and a mail client can turn it into a link. Marks between them are
    // skipped. "St. John" and "J.R." pass.
    private static readonly Regex DomainLike = new(@"\.\p{M}*\p{L}\p{M}*\p{L}", RegexOptions.Compiled);

    public static NameValidationResult Validate(NameCollection collection, string? first, string? last)
    {
        if (collection == NameCollection.None)
        {
            return new NameValidationResult(SubscriberNames.None, []);
        }

        var normalisedFirst = Normalise(first);
        var normalisedLast = Normalise(last);

        var errors = new List<NameFieldError>();
        ValidateField("FirstName", normalisedFirst, collection == NameCollection.Required, errors);
        ValidateField("LastName", normalisedLast, collection == NameCollection.Required, errors);

        if (errors.Count > 0)
        {
            return new NameValidationResult(null, errors);
        }

        return new NameValidationResult(
            new SubscriberNames(
                string.IsNullOrEmpty(normalisedFirst) ? null : normalisedFirst,
                string.IsNullOrEmpty(normalisedLast) ? null : normalisedLast),
            []);
    }

    private static void ValidateField(string field, string normalised, bool required, List<NameFieldError> errors)
    {
        if (normalised.Length == 0)
        {
            if (required)
            {
                errors.Add(new NameFieldError(field, $"Enter your {(field == "FirstName" ? "first" : "last")} name"));
            }
            return;
        }

        if (normalised.Length > MaxLength)
        {
            errors.Add(new NameFieldError(
                field, $"{(field == "FirstName" ? "First" : "Last")} name must be {MaxLength} characters or fewer"));
            return;
        }

        if (!Allowed.IsMatch(normalised))
        {
            errors.Add(new NameFieldError(
                field,
                $"{(field == "FirstName" ? "First" : "Last")} name must only include letters, spaces, " +
                "hyphens, apostrophes and full stops"));
            return;
        }

        if (DomainLike.IsMatch(normalised))
        {
            errors.Add(new NameFieldError(
                field, $"{(field == "FirstName" ? "First" : "Last")} name must not look like a web address"));
        }
    }

    /// <summary>
    /// The names to store when a signed-in person joins a list. The names come from the sign-in
    /// claims or from the names form, and pass the same rules as a typed name. Returns null when the
    /// list requires names and the two names do not both pass: the person must then type them. On
    /// an optional list, a name that does not pass is left out, and the other name is kept.
    /// </summary>
    public static SubscriberNames? ForSignedInJoin(NameCollection collection, string? first, string? last)
    {
        var both = Validate(collection, first, last);
        if (both.IsValid) return both.Names;
        if (collection == NameCollection.Required) return null;

        var firstOnly = Validate(NameCollection.Optional, first, null);
        var lastOnly = Validate(NameCollection.Optional, null, last);
        return new SubscriberNames(
            firstOnly.IsValid ? firstOnly.Names!.First : null,
            lastOnly.IsValid ? lastOnly.Names!.Last : null);
    }

    // Applies Unicode compatibility composition (NFKC), then trims and collapses any run of
    // internal whitespace to a single space. NFKC turns a full-width full stop into "." and an
    // accent typed as a separate character into one letter, so the rules see what a reader sees.
    // Text that is not valid Unicode cannot be normalised. It is kept as typed, and the allow-list
    // then refuses it.
    private static string Normalise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        string composed;
        try
        {
            composed = value.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            composed = value;
        }

        return Regex.Replace(composed.Trim(), @"\s+", " ");
    }
}
