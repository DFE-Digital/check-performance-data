using System.Text.Json;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.RulesEngine.Json;

namespace DfE.CheckPerformanceData.Application.UnitTests.RulesEngine;

public sealed class LookupsJsonTests
{
    [Fact]
    public void Parse_ReadsVersionAndCountries()
    {
        var lookups = LookupsJson.Parse("""
            {
              // a comment
              "version": "2026.12.02-01",
              "countries": { "FR": ["French"], "CA": ["English", "French"] }
            }
            """);

        Assert.Equal("2026.12.02-01", lookups.Version);
        Assert.Equal(["English", "French"], lookups.CountryLanguages["CA"]);
        Assert.Equal(2, lookups.CountryLanguages.Count);
    }

    [Theory]
    [InlineData("""{ "countries": { "FR": null } }""")]
    [InlineData("""{ "countries": { "FR": ["French", null] } }""")]
    public void Parse_Throws_WhenALanguageListOrLanguageIsNull(string json)
    {
        // A hand-edited blob can hold a null. The seeder treats only JsonException as "not valid".
        Assert.Throws<JsonException>(() => LookupsJson.Parse(json));
    }

    [Fact]
    public void Parse_Throws_WhenCountriesIsMissing()
    {
        // The flat map without a "countries" object is not the format.
        Assert.Throws<JsonException>(() => LookupsJson.Parse("""{ "FR": ["French"] }"""));
    }

    [Fact]
    public void Serialise_ThenParse_KeepsVersionAndCountries()
    {
        var original = new Lookups(
            new Dictionary<string, IReadOnlyList<string>> { ["GB-WLS"] = ["English", "Welsh"] },
            "2026.12.02-134502");

        var parsed = LookupsJson.Parse(LookupsJson.Serialise(original));

        Assert.Equal("2026.12.02-134502", parsed.Version);
        Assert.Equal(["English", "Welsh"], parsed.CountryLanguages["GB-WLS"]);
    }

    [Fact]
    public void Serialise_KeepsCountryCodesAsWritten()
    {
        var json = LookupsJson.Serialise(new Lookups(
            new Dictionary<string, IReadOnlyList<string>> { ["GB-ENG"] = ["English"] }, "v"));

        Assert.Contains("\"GB-ENG\"", json);
        Assert.Contains("\"countries\"", json);
        Assert.Contains("\"version\"", json);
    }
}
