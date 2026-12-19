using System.Globalization;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides whether a URL placeholder's value is safe to drop, unescaped, into an email. A page
/// title cannot carry a link (the escaper stops that), but a URL placeholder is inserted verbatim
/// by design — so this is the only thing standing between it and an address the administrator never
/// wrote and never reviewed.
/// </summary>
public static class EmailLinkGuard
{
    // Markdown-link-breaking characters. A value containing any of these could close the
    // "[text](" it sits inside and open a second, attacker-controlled link even though the guard
    // otherwise accepted the host. Backslash is here too: a browser normalises a leading "/\" to
    // the protocol-relative "//", so a root-relative path could otherwise smuggle one past the
    // no-base branch below.
    private static readonly char[] LinkBreakingChars = [' ', '\t', '\r', '\n', '(', ')', '[', ']', '<', '>', '"', '\\'];

    /// <summary>Joins a root-relative path onto a base URL. A blank base returns the path unchanged.</summary>
    public static string Absolute(string pathOrUrl, string? linkBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(linkBaseUrl)) return pathOrUrl;
        return $"{linkBaseUrl.TrimEnd('/')}/{pathOrUrl.TrimStart('/')}";
    }

    /// <summary>
    /// Fails closed: anything not explicitly allowed is rejected. Rules: scheme, host and port must
    /// match the configured base; with no base, only a root-relative path is allowed.
    /// </summary>
    public static bool TryCheck(string? value, string? linkBaseUrl, out string normalised)
    {
        normalised = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (value.IndexOfAny(LinkBreakingChars) >= 0) return false;

        // Control characters and Unicode format characters (zero-width space, joiners, bidi
        // overrides) are invisible in a rendered email but still part of the URL — a host that
        // looks safe to a reviewer could hide one of these splitting it apart.
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format)
            {
                return false;
            }
        }

        // A base that is set but is not an absolute address is a misconfiguration. Fail closed
        // instead of falling through to the no-base rule below.
        if (!string.IsNullOrWhiteSpace(linkBaseUrl) && !Uri.TryCreate(linkBaseUrl, UriKind.Absolute, out _)) return false;

        if (Uri.TryCreate(linkBaseUrl, UriKind.Absolute, out var baseUri))
        {
            // The base must be a web address. A base of any other scheme allows nothing.
            if (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp) return false;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate)) return false;

            // User info ("name:pass@host") can make a link look like it points somewhere else.
            if (candidate.UserInfo.Length > 0) return false;

            var matches =
                string.Equals(candidate.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) &&
                candidate.Port == baseUri.Port;
            if (!matches) return false;

            normalised = candidate.AbsoluteUri;
            return true;
        }

        // No base configured: only a root-relative path is allowed. An absolute URL is refused
        // because there is nothing to compare its host with.
        if (!value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal)) return false;

        normalised = value;
        return true;
    }
}
