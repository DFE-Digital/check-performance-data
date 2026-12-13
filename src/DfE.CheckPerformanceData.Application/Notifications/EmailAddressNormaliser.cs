using System.Globalization;
using System.Net.Mail;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Syntactic validation of an email address typed into a request, shared by every endpoint that
/// sends mail to an address the caller chose — open mailing-list signup and template test sends.
///
/// Deliberately permissive. The authoritative test of an address is whether the email arrives, and
/// a stricter pattern only ever rejects real addresses — so this rules out obvious rubbish and
/// leaves the rest to the round trip. No MX lookup, no SMTP probe.
/// </summary>
public static class EmailAddressNormaliser
{
    /// <summary>
    /// Trims, checks length, parses with <see cref="MailAddress"/> and lower-cases the result.
    /// Rejects a display-name form such as <c>"Jane &lt;jane@example.com&gt;"</c> — only a bare
    /// <c>mailbox@domain.tld</c> is accepted — by requiring the parsed address to equal what was
    /// typed.
    /// </summary>
    public static bool TryNormalise(string? email, out string normalised)
    {
        normalised = string.Empty;
        if (string.IsNullOrWhiteSpace(email)) return false;

        var trimmed = email.Trim();
        if (trimmed.Length > 320) return false;

        try
        {
            var parsed = new MailAddress(trimmed);
            if (!parsed.Host.Contains('.')) return false;
            if (!string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase)) return false;

            normalised = parsed.Address.ToLowerInvariant();
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The stored form of an address: trimmed and lower-cased. It does not validate. Use it for an
    /// address that is already trusted, such as a sign-in claim or a logged recipient, and wherever
    /// two forms of one address must compare equal.
    /// </summary>
    public static string Normalise(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    private static readonly IdnMapping Idn = new();

    /// <summary>
    /// The key that sign-up rate limits count against, so that every form of one mailbox shares one
    /// allowance. It is never stored as the address: the subscriber row keeps the address as typed.
    /// <list type="bullet">
    /// <item>Lower-cases the whole address.</item>
    /// <item>Removes a <c>+tag</c> from the local part, for every domain. Most mail providers deliver
    /// <c>jane+anything@</c> to <c>jane@</c>.</item>
    /// <item>For gmail.com and googlemail.com only, removes the dots from the local part and uses
    /// gmail.com. Gmail ignores the dots, and the two domains are one mailbox.</item>
    /// <item>Converts a Unicode domain to its ASCII (punycode) form.</item>
    /// </list>
    /// A quoted local part, or one that the rules would make empty, stays as it is. The function never
    /// throws. If the value is not an address, it returns the value lower-cased.
    /// </summary>
    public static string MailboxKey(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;

        var lowered = Normalise(address);
        var at = lowered.LastIndexOf('@');
        if (at <= 0 || at == lowered.Length - 1) return lowered;

        var local = lowered[..at];
        var domain = AsciiDomain(lowered[(at + 1)..]);

        if (local.StartsWith('"')) return $"{local}@{domain}";

        var plus = local.IndexOf('+');
        if (plus > 0) local = local[..plus];

        if (domain is "gmail.com" or "googlemail.com")
        {
            domain = "gmail.com";
            var undotted = local.Replace(".", string.Empty, StringComparison.Ordinal);
            if (undotted.Length > 0) local = undotted;
        }

        return $"{local}@{domain}";
    }

    private static string AsciiDomain(string domain)
    {
        try
        {
            return Idn.GetAscii(domain);
        }
        catch (ArgumentException)
        {
            return domain;
        }
    }
}
