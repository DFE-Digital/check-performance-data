namespace DfE.CheckPerformanceData.Application.RulesEngine;

/// <summary>
/// Reference data loaded alongside the rules. The country-languages map underpins
/// the <see cref="Predicate.OfficialLanguageIs"/> predicate, and lives in its own
/// blob so business users can update it independently of the rules document.
/// </summary>
/// <param name="CountryLanguages">
/// Country code (ISO 3166-1 alpha-2 or alpha-3) → list of official language names.
/// Lookup is case-insensitive on the language but exact on the country code.
/// </param>
/// <param name="Version">
/// The document version (<c>yyyy.MM.dd-NN</c> for the seed, <c>yyyy.MM.dd-HHmmss</c> for an admin
/// save). The seeder compares it to decide if the bundled seed replaces the stored map.
/// </param>
public sealed record Lookups(IReadOnlyDictionary<string, IReadOnlyList<string>> CountryLanguages, string? Version = null)
{
    public static readonly Lookups Empty = new(new Dictionary<string, IReadOnlyList<string>>());

    /// <summary>True when the country code is in the map, so the map can say which languages are official there.</summary>
    public bool IsKnownCountry(string countryCode) => CountryLanguages.ContainsKey(countryCode);

    /// <summary>Returns true iff the country is known and has the language as an official language.</summary>
    public bool CountryHasOfficialLanguage(string countryCode, string language)
    {
        if (!CountryLanguages.TryGetValue(countryCode, out var languages)) return false;
        foreach (var entry in languages)
        {
            if (string.Equals(entry, language, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
