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
/// where the service id and secret are each meant to be a GUID. This mirrors what the Notify SDK
/// itself (<c>Notify.Client.NotificationClient</c>) actually checks before it will construct a
/// client, which — proven against the real SDK by
/// <c>NotifyApiKeyFormatSdkContractTests</c> — is only the length and the absence of a literal
/// space, not whether the service id or secret substrings are valid GUIDs, and not whether the
/// name is non-empty. Matching the SDK's real rule (rather than the stricter one the shape above
/// suggests) means a key this method accepts is a key the SDK will accept too.
/// </summary>
public static class NotifyApiKeyFormat
{
    private const int SecretLength = 36;
    private const int ServiceIdLength = 36;

    /// <summary>The shortest a key can be: a one-character name, two separating dashes, a
    /// 36-character service id and a 36-character secret.</summary>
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
        var last4 = trimmed[^4..];

        parts = new NotifyApiKeyParts(name, serviceId, last4);
        return true;
    }

    public static bool IsValid(string? raw) => TryParse(raw, out _);
}
