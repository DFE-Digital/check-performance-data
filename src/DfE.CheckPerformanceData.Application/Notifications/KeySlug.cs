using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Makes the stable key of a template or a rule from the name an admin typed.</summary>
public static partial class KeySlug
{
    private const int MaxLength = 60;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAlphanumeric();

    /// <summary>Lower case, letters and digits joined by single hyphens, at most 60 characters.
    /// <paramref name="fallback"/> when nothing usable is left.</summary>
    public static string From(string? name, string fallback)
    {
        var lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var slug = NotAlphanumeric().Replace(lowered, "-").Trim('-');
        if (slug.Length > MaxLength) slug = slug[..MaxLength].Trim('-');
        return string.IsNullOrEmpty(slug) ? fallback : slug;
    }

    /// <summary>The slug, or the slug with -2, -3 and so on, whichever <paramref name="isTaken"/> says is free.</summary>
    public static async Task<string> UniqueAsync(string baseSlug, Func<string, Task<bool>> isTaken)
    {
        var candidate = baseSlug;
        var suffix = 1;
        while (await isTaken(candidate))
        {
            suffix++;
            candidate = $"{baseSlug}-{suffix}";
        }

        return candidate;
    }
}
