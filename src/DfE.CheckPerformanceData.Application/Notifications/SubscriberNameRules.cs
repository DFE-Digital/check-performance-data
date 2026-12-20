using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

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

    // Raw text longer than this is refused before it is normalised or matched, so the form cannot
    // make the server work on a huge body. Normalising only shrinks text that a real name holds:
    // a letter with its marks becomes one letter, and a run of spaces becomes one space. A bound
    // of four times the limit leaves room for a name typed with marks as separate characters.
    private const int MaxRawLength = MaxLength * 4;

    // Every pattern has a match timeout. A match that runs out of time counts as a name that does
    // not pass (the rules fail closed).
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    // A combining mark is allowed only straight after a letter or another mark, so an accent
    // typed as a separate character passes, but a mark cannot hide between other characters.
    // Characters that show nothing (the combining grapheme joiner, zero-width spaces and joiners,
    // the word joiner and the byte order mark) are refused, even after a letter.
    private static readonly Regex Allowed = new(
        @"^(?!.*[\u034F\u180B-\u180F\u200B-\u200F\u2060-\u2064\uFEFF])(?:\p{L}\p{M}*|[' ’.\-])+$",
        RegexOptions.Compiled, MatchTimeout);

    // A full stop followed directly by two or more letters reads as a domain, such as
    // "www.evil.example", and a mail client can turn it into a link. Marks between them are
    // skipped. "St. John" and "J.R." pass.
    private static readonly Regex DomainLike = new(@"\.\p{M}*\p{L}\p{M}*\p{L}", RegexOptions.Compiled, MatchTimeout);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled, MatchTimeout);

    public static NameValidationResult Validate(NameCollection collection, string? first, string? last)
    {
        if (collection == NameCollection.None)
        {
            return new NameValidationResult(SubscriberNames.None, []);
        }

        var normalisedFirst = Normalise(first, out var firstProblem);
        var normalisedLast = Normalise(last, out var lastProblem);

        var errors = new List<NameFieldError>();
        ValidateField("FirstName", normalisedFirst, firstProblem, collection == NameCollection.Required, errors);
        ValidateField("LastName", normalisedLast, lastProblem, collection == NameCollection.Required, errors);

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

    private static void ValidateField(
        string field, string normalised, NameProblem problem, bool required, List<NameFieldError> errors)
    {
        if (problem == NameProblem.TooLong)
        {
            errors.Add(TooLongError(field));
            return;
        }

        if (problem == NameProblem.Unmatchable)
        {
            errors.Add(NotAllowedError(field));
            return;
        }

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
            errors.Add(TooLongError(field));
            return;
        }

        if (!TryMatch(Allowed, normalised, out var allowed) || !allowed)
        {
            errors.Add(NotAllowedError(field));
            return;
        }

        // Marks, spaces, hyphens, apostrophes and full stops are allowed, but a name of only those
        // (".", "-") is not a name.
        if (!normalised.Any(char.IsLetter))
        {
            errors.Add(new NameFieldError(
                field, $"{(field == "FirstName" ? "First" : "Last")} name must include at least one letter"));
            return;
        }

        if (!TryMatch(DomainLike, normalised, out var domainLike) || domainLike)
        {
            errors.Add(new NameFieldError(
                field, $"{(field == "FirstName" ? "First" : "Last")} name must not look like a web address"));
        }
    }

    private static NameFieldError TooLongError(string field) =>
        new(field, $"{(field == "FirstName" ? "First" : "Last")} name must be {MaxLength} characters or fewer");

    private static NameFieldError NotAllowedError(string field) =>
        new(
            field,
            $"{(field == "FirstName" ? "First" : "Last")} name must only include letters, spaces, " +
            "hyphens, apostrophes and full stops");

    // False when the pattern ran out of time. The caller then treats the name as not passing.
    private static bool TryMatch(Regex pattern, string text, out bool matched)
    {
        try
        {
            matched = pattern.IsMatch(text);
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            matched = false;
            return false;
        }
    }

    private enum NameProblem { None, TooLong, Unmatchable }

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
    private static string Normalise(string? value, out NameProblem problem)
    {
        problem = NameProblem.None;
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        if (value.Length > MaxRawLength)
        {
            problem = NameProblem.TooLong;
            return string.Empty;
        }

        string composed;
        try
        {
            composed = value.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            composed = value;
        }

        try
        {
            return Whitespace.Replace(composed.Trim(), " ");
        }
        catch (RegexMatchTimeoutException)
        {
            problem = NameProblem.Unmatchable;
            return string.Empty;
        }
    }
}
