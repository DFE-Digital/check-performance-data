using System.Globalization;
using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The rule for the display name that DfE Sign-in supplies. The identity provider owns the name,
/// so it is not held to <see cref="SubscriberNameRules"/>, which governs names a person types. It
/// is cleaned and cut to fit the column instead of being refused: a long or odd name must never
/// stop a person following a page or signing in.
/// </summary>
public static class SubscriberDisplayName
{
    /// <summary>The length of the stored column.</summary>
    public const int MaxLength = 200;

    public static string? Normalise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        // Control characters (including line breaks) and format characters (zero-width spaces and
        // joiners, bidirectional overrides, the byte order mark) are removed: they show nothing,
        // or they change how the text around them reads.
        var clean = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            clean.Append(c);
        }

        var text = clean.ToString().Trim();
        if (text.Length > MaxLength)
        {
            // Do not cut between the two halves of a surrogate pair.
            var length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            text = text[..length].TrimEnd();
        }

        return text.Length == 0 ? null : text;
    }
}
