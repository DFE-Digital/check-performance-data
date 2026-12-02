using System.Text.Json;

namespace DfE.CheckPerformanceData.Application.RulesEngine.Json;

/// <summary>
/// Reads and writes the country-languages document. The format is
/// <c>{ "version": "yyyy.MM.dd-NN", "countries": { "FR": ["French"] } }</c>. The version lets
/// the rules-config seeder replace a stored map only when the bundled seed is newer (#994).
/// </summary>
public static class LookupsJson
{
    private sealed record Document(string? Version, Dictionary<string, List<string>>? Countries);

    /// <summary>
    /// Parses the document. Throws <see cref="JsonException"/> when it has no "countries" object,
    /// or when a language list or a language is null. Callers treat a JsonException as "not valid".
    /// </summary>
    public static Lookups Parse(string json)
    {
        var document = JsonSerializer.Deserialize<Document>(json, RulesJson.Options)
            ?? throw new JsonException("The country-languages JSON is empty.");
        if (document.Countries is null)
            throw new JsonException("The country-languages JSON has no \"countries\" object.");
        foreach (var (code, languages) in document.Countries)
        {
            if (languages is null || languages.Any(l => l is null))
                throw new JsonException($"The country-languages JSON has a null language for \"{code}\".");
        }

        return new Lookups(
            document.Countries.ToDictionary(kvp => kvp.Key, kvp => (IReadOnlyList<string>)kvp.Value.ToArray()),
            document.Version);
    }

    public static string Serialise(Lookups lookups) =>
        JsonSerializer.Serialize(
            new Document(lookups.Version, lookups.CountryLanguages.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToList())),
            RulesJson.Options);
}
