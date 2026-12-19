namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Masks a normalised email address for display in an audit or a "recent sends" table — enough for
/// an operator to recognise repeated sends to the same target without reading the address itself.
/// The domain is masked too, not just the local part: there is no retention purge on the audit
/// table this feeds, and a full domain can identify a person on a vanity domain.
/// </summary>
public static class RecipientMask
{
    /// <summary>
    /// <c>jane.smith@gmail.com</c> becomes <c>j•••@g•••.com</c>: the first character of the local
    /// part, then the first character of the domain's first label, then its last label unmasked.
    /// </summary>
    public static string Mask(string normalisedAddress)
    {
        var at = normalisedAddress.IndexOf('@');
        if (at < 0) return normalisedAddress;

        var local = normalisedAddress[..at];
        var domain = normalisedAddress[(at + 1)..];

        var localMasked = local.Length > 0 ? $"{local[0]}•••" : "•••";

        var labels = domain.Split('.');
        var firstLabel = labels.Length > 0 ? labels[0] : string.Empty;
        var lastLabel = labels.Length > 1 ? labels[^1] : string.Empty;
        var firstMasked = firstLabel.Length > 0 ? $"{firstLabel[0]}•••" : "•••";
        var domainMasked = lastLabel.Length > 0 ? $"{firstMasked}.{lastLabel}" : firstMasked;

        return $"{localMasked}@{domainMasked}";
    }

    /// <summary>The first 8 characters of a hash, or an em dash when there is none to show.</summary>
    public static string Fingerprint(string? hash) =>
        string.IsNullOrEmpty(hash) ? "—" : hash[..Math.Min(8, hash.Length)];

    /// <summary>
    /// Masks an identity string when it looks like an address; a display name or opaque subject id
    /// is returned as it is, because there is nothing there to protect.
    /// </summary>
    public static string? MaskIdentity(string? value) =>
        value is not null && value.Contains('@') ? Mask(EmailAddressNormaliser.Normalise(value)) : value;
}
