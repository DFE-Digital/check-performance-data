using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// A rule's scope is a page-path prefix, matched on whole segments. Pure and static so it can be
/// unit tested without a database, and shared between validation (does this look like a path?) and
/// resolution (does this rule cover this page?).
/// </summary>
public static class NotificationRuleScope
{
    private const int MaxLength = 2048;

    // The same shape as a page-tree path. Duplicated rather than referenced because Application
    // cannot see Web's PageNodePathValidator. \z, not $: $ also matches before a final newline.
    private static readonly Regex PathPattern =
        new(@"^[a-z0-9]+(-[a-z0-9]+)*(/[a-z0-9]+(-[a-z0-9]+)*)*\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Trims whitespace and leading/trailing slashes and lower-cases the result. An empty result is
    /// the site-wide scope. Returns null when the (non-empty) result does not look like a page path
    /// or exceeds <see cref="MaxLength"/> characters.
    /// </summary>
    public static string? Normalise(string? input)
    {
        var trimmed = (input ?? string.Empty).Trim().Trim('/').ToLowerInvariant();
        if (trimmed.Length == 0) return string.Empty;
        if (trimmed.Length > MaxLength) return null;
        return PathPattern.IsMatch(trimmed) ? trimmed : null;
    }

    /// <summary>
    /// Whether a rule scoped to <paramref name="prefix"/> covers <paramref name="pagePath"/>. The
    /// empty prefix covers everything; otherwise the page path must equal the prefix or start with
    /// it followed by a slash — a whole-segment match, so "guidance" does not cover "guidance-old".
    /// </summary>
    public static bool Covers(string prefix, string pagePath)
    {
        // A malformed prefix covers nothing. Read as empty, it would cover the whole site.
        if (Normalise(prefix) is not { } normalisedPrefix) return false;
        var normalisedPath = Normalise(pagePath) ?? string.Empty;

        if (normalisedPrefix.Length == 0) return true;
        return normalisedPath == normalisedPrefix
            || normalisedPath.StartsWith(normalisedPrefix + "/", StringComparison.Ordinal);
    }
}
