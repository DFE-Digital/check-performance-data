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
}
