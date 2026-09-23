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
    // otherwise accepted the host.
    private static readonly char[] LinkBreakingChars = [' ', '\t', '\r', '\n', '(', ')', '[', ']', '<', '>', '"'];

    /// <summary>Joins a root-relative path onto a base URL. A blank base returns the path unchanged.</summary>
    public static string Absolute(string pathOrUrl, string? linkBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(linkBaseUrl)) return pathOrUrl;
        return $"{linkBaseUrl.TrimEnd('/')}/{pathOrUrl.TrimStart('/')}";
    }

    /// <summary>
    /// Fails closed: anything not explicitly allowed is rejected. See the ticket plan for the exact
    /// rule table — scheme, host and port must match the configured base, or (with no base
    /// configured) the value must be a root-relative path.
    /// </summary>
    public static bool TryCheck(string? value, string? linkBaseUrl, out string normalised)
    {
        normalised = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (value.IndexOfAny(LinkBreakingChars) >= 0) return false;

        if (Uri.TryCreate(linkBaseUrl, UriKind.Absolute, out var baseUri))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate)) return false;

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
