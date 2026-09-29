namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// The parts of a GOV.UK Notify API key worth keeping once it has passed
/// <see cref="NotifyApiKeyFormat.TryParse"/>. Deliberately holds nothing that lets the secret half
/// be reconstructed — only the label the admin gave the key in Notify, the service id (not
/// secret), and the last 4 characters of the secret, which is all the settings page ever needs to
/// show.
/// </summary>
public sealed record NotifyApiKeyParts(string Name, string ServiceId, string Last4);

/// <summary>
/// Whether a string is shaped like a GOV.UK Notify API key — <c>{name}-{serviceId}-{secret}</c>,
/// where the service id and secret are each a GUID. The Notify SDK's constructor
/// (<c>Notify.Client.NotificationClient</c>) accepts a wider set of strings than this — only the
/// length and the absence of a literal space, not whether the service id or secret substrings
/// parse as GUIDs — but every authenticated call made with a key outside that stricter shape
/// fails, wrapped in an <c>AggregateException</c> around a <c>NotifyAuthException</c>. This
/// method requires GUIDs on both segments so that a key it accepts is a key the SDK can actually
/// authenticate with, not merely construct a client from; <c>NotifyApiKeyFormatSdkContractTests</c>
/// proves both halves of that against the real SDK.
/// </summary>
public static class NotifyApiKeyFormat
{
    private const int SecretLength = 36;
    private const int ServiceIdLength = 36;

    /// <summary>The shortest a key can be: an empty name, two separating dashes, a 36-character
    /// service id and a 36-character secret.</summary>
    private const int MinimumLength = SecretLength + ServiceIdLength + 2;

    public static bool TryParse(string? raw, out NotifyApiKeyParts? parts)
    {
        parts = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        if (trimmed.Contains(' ')) return false;
        if (trimmed.Length < MinimumLength) return false;

        var name = trimmed[..^MinimumLength];
        var serviceId = trimmed[^(SecretLength + ServiceIdLength + 1)..^(SecretLength + 1)];
        var secret = trimmed[^SecretLength..];

        if (!Guid.TryParse(serviceId, out _) || !Guid.TryParse(secret, out _)) return false;

        parts = new NotifyApiKeyParts(name, serviceId, secret[^4..]);
        return true;
    }

    public static bool IsValid(string? raw) => TryParse(raw, out _);
}
