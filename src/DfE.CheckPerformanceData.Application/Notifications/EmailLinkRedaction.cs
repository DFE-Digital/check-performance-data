using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The one rule for the tokens in email links. A confirm, preferences or unsubscribe link carries
/// a token that acts for the subscriber without a sign-in, and the preferences and unsubscribe
/// tokens stay valid for 12 months. Nothing that keeps text (the email log, the request log, analytics) may
/// keep a token. This replaces each token with <see cref="Marker"/> and keeps the rest of the link.
/// </summary>
public static partial class EmailLinkRedaction
{
    /// <summary>What a stored link holds in place of its token.</summary>
    public const string Marker = "[redacted]";

    public const string ConfirmPrefix = "/notifications/confirm/";
    public const string PreferencesPrefix = "/notifications/preferences/";
    public const string UnsubscribePrefix = "/notifications/unsubscribe/";

    /// <summary>The path of a confirm link. Every sender builds the link here, so it matches its prefix.</summary>
    public static string ConfirmPath(string token) => ConfirmPrefix + token;

    /// <summary>The path of a preferences link.</summary>
    public static string PreferencesPath(string token) => PreferencesPrefix + token;

    /// <summary>The path of an unsubscribe link.</summary>
    public static string UnsubscribePath(string token) => UnsubscribePrefix + token;

    /// <summary>
    /// The paths whose next segment is a token. The trailing slash is part of each prefix: the
    /// page with no token is not a token page.
    /// </summary>
    public static IReadOnlyList<string> TokenPathPrefixes { get; } = [ConfirmPrefix, PreferencesPrefix, UnsubscribePrefix];

    /// <summary>
    /// <paramref name="text"/> with the token of each token link replaced by <see cref="Marker"/>.
    /// The link can be absolute or relative, alone or inside other text such as an email body.
    /// Case-insensitive. A token is base64url text, and a percent-encoded character counts as part of it, so
    /// the match stops at any other character. A
    /// minted token has 43 characters. A shorter segment, such as the "sample" in a test email, is
    /// not a token and stays, so the test email can be sent again.
    /// </summary>
    public static string? Redact(string? text) =>
        string.IsNullOrEmpty(text) ? text : TokenLink().Replace(text, "${prefix}" + Marker);

    /// <summary>Whether <paramref name="text"/> holds a token link whose token is masked.</summary>
    public static bool HoldsMaskedLink(string? text) =>
        text is not null
        && TokenPathPrefixes.Any(prefix => text.Contains(prefix + Marker, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="text"/> with <paramref name="token"/> in each masked link that starts with
    /// <paramref name="prefix"/>. Links of other kinds stay masked.
    /// </summary>
    public static string Fill(string text, string prefix, string token) =>
        text.Replace(prefix + Marker, prefix + token, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether every masked token link in <paramref name="text"/> points at this service: the link
    /// starts with <paramref name="linkBaseUrl"/> exactly, or, with no base configured, starts at
    /// the root. A masked link to another host, or one that only has the service's address inside
    /// a longer address, is not ours to fill with a live token.
    /// </summary>
    public static bool MaskedLinksAreUnder(string? text, string? linkBaseUrl)
    {
        if (string.IsNullOrEmpty(text)) return true;

        var expected = string.IsNullOrWhiteSpace(linkBaseUrl) ? string.Empty : linkBaseUrl.Trim().TrimEnd('/');
        foreach (var prefix in TokenPathPrefixes)
        {
            var from = 0;
            while (text.IndexOf(prefix + Marker, from, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
            {
                var start = at;
                while (start > 0 && !LinkEnds(text[start - 1])) start--;

                var origin = text[start..at];
                if (!string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase)) return false;
                if (expected.Length > 0 && !EmailLinkGuard.TryCheck(origin + prefix + "x", expected, out _)) return false;

                from = at + prefix.Length;
            }
        }

        return true;
    }

    // The characters that end a link in an email body: white space, brackets, quotes and angle brackets.
    private static bool LinkEnds(char ch) => char.IsWhiteSpace(ch) || "()[]<>\"'".Contains(ch);

    /// <summary>The tokens in the preferences links that <paramref name="text"/> holds. Found by the
    /// same rule as every other token link, so the case of the path and a percent-encoded character
    /// are read the same way.</summary>
    public static IReadOnlyList<string> PreferencesTokensIn(string? text) =>
        TokenLinksIn(text)
            .Where(l => string.Equals(l.Prefix, PreferencesPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(l => Uri.UnescapeDataString(l.Token))
            .Distinct()
            .ToList();

    /// <summary>The prefix and token of each token link that <paramref name="text"/> holds.</summary>
    public static IReadOnlyList<(string Prefix, string Token)> TokenLinksIn(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : TokenLink().Matches(text).Select(m => (m.Groups["prefix"].Value, m.Groups["token"].Value)).Distinct().ToList();

    [GeneratedRegex(
        "(?<prefix>/notifications/(?:confirm|preferences|unsubscribe)/)(?<token>(?:[A-Za-z0-9_-]|%[0-9A-Fa-f]{2}){32,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TokenLink();
}
