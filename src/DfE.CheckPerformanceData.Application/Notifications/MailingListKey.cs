using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns whatever an admin typed as a list name into the stable identifier stored on the row.
///
/// Keys end up in URLs, in exported file names and in a Content-Disposition header, so the result
/// is restricted to ASCII letters, digits and hyphens — <c>char.IsLetterOrDigit</c> would let a
/// non-ASCII letter like "é" through, which is fine in a name but not in a path segment or a
/// downloaded file's name.
/// </summary>
public static partial class MailingListKey
{
    /// <summary>Matches the column length on <c>mailing_lists.key</c>.</summary>
    public const int MaxLength = 100;

    /// <summary>Lower-cases, replaces every character that is not an ASCII letter or digit with a
    /// hyphen, collapses runs of hyphens, and trims them from both ends. Null or blank becomes an
    /// empty string.</summary>
    public static string Normalise(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;

        var lowered = key.Trim().ToLowerInvariant();
        var hyphenated = new string(lowered
            .Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-')
            .ToArray());

        return CollapseHyphens().Replace(hyphenated, "-").Trim('-');
    }

    /// <summary>"new" collides with the create route (<c>/admin/notifications/lists/new</c>), so it
    /// can never be used as a list's key. Case-insensitive because the check runs against whatever
    /// an admin typed, before <see cref="Normalise"/> has necessarily been applied.</summary>
    public static bool IsReserved(string key) =>
        string.Equals(key, "new", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("-+")]
    private static partial Regex CollapseHyphens();
}
