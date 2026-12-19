using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Makes a recorded delivery error safe to show on an admin screen. The text comes from Notify's
/// own error bodies and from unhandled exception messages, neither of which is guaranteed free of
/// the address that was being sent to.
/// </summary>
public static partial class SendErrorText
{
    [GeneratedRegex(@"[^\s@<>""'(),;:]+@[^\s@<>""'(),;:]+\.[^\s@<>""'(),;:]+")]
    private static partial Regex AddressPattern();

    /// <summary>Masks anything shaped like an email address, then truncates. Null or blank stays
    /// null, so the view can treat "no error" and "redacted to nothing" the same way.</summary>
    public static string? Redact(string? error, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(error)) return null;

        var masked = AddressPattern().Replace(
            error, match => RecipientMask.Mask(match.Value.ToLowerInvariant()));

        return masked.Length > maxLength ? masked[..maxLength] + "…" : masked;
    }
}
