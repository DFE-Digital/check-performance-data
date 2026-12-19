namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Shared by every form that lets an administrator type more than one destination address at
/// once: the admin test-email form and the multi-address template test send. Splits on commas and
/// semicolons, trims, drops empty entries, normalises with <see cref="EmailAddressNormaliser"/>
/// and de-duplicates on the normalised form so the same address typed twice (in any case) counts
/// once against the send cap and the rate limits.
/// </summary>
public static class RecipientList
{
    private static readonly char[] Separators = [',', ';'];

    public static RecipientListResult Parse(string? raw, int max)
    {
        var parts = (raw ?? string.Empty).Split(
            Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var addresses = new List<string>();
        var invalid = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in parts)
        {
            if (!EmailAddressNormaliser.TryNormalise(part, out var normalised))
            {
                invalid.Add(part);
                continue;
            }

            if (seen.Add(normalised))
            {
                addresses.Add(normalised);
            }
        }

        return new RecipientListResult(
            Addresses: addresses,
            Invalid: invalid,
            IsEmpty: addresses.Count == 0 && invalid.Count == 0,
            TooMany: addresses.Count > max);
    }
}
