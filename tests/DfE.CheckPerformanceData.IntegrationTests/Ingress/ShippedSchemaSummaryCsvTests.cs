using System.Text.Json;
using DfE.CheckPerformanceData.Web.Seeding;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// A schema that declares x-summary-csv names, for each field, the summary CSVs the field sits in:
// state, independent, fe-college or non-maintained-special. A field without x-summary-csv sits in
// every summary CSV. These tests read every shipped schema, so a typo in a summary CSV key fails
// here. They check the rules, not which summary CSVs a schema declares.
public sealed class ShippedSchemaSummaryCsvTests
{
    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    private static readonly string[] SummaryCsvKeys =
        ["state", "independent", "fe-college", "non-maintained-special"];

    public static TheoryData<string> SummaryCsvSchemas()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(IngressFolder, "*_schema.json", SearchOption.AllDirectories))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            if (json.RootElement.TryGetProperty("properties", out var properties))
            {
                foreach (var property in properties.EnumerateObject())
                {
                    if (property.Value.TryGetProperty("x-summary-csv", out _))
                    {
                        data.Add(Path.GetRelativePath(IngressFolder, file));
                        break;
                    }
                }
            }
        }
        return data;
    }

    [Fact]
    public void At_least_one_shipped_schema_declares_summary_csvs()
    {
        Assert.NotEmpty(SummaryCsvSchemas());
    }

    [Theory]
    [MemberData(nameof(SummaryCsvSchemas))]
    public void A_summary_csv_schema_uses_only_the_summary_csv_keys(string file)
    {
        Assert.All(SummaryCsvs(file), summaryCsvs =>
            Assert.All(summaryCsvs, summaryCsv => Assert.Contains(summaryCsv, SummaryCsvKeys)));
    }

    [Theory]
    [MemberData(nameof(SummaryCsvSchemas))]
    public void A_summary_csv_field_names_a_non_empty_list_that_contains_state(string file)
    {
        Assert.All(SummaryCsvs(file), summaryCsvs =>
        {
            Assert.NotEmpty(summaryCsvs);
            Assert.Contains("state", summaryCsvs);
        });
    }

    // The dev seed blanks every field of the independent school's row that is not in the
    // independent summary CSV, so the two must name the same fields. LAESTAB is the row key; the
    // seed always gives it a value, so it sits outside the set.
    [Fact]
    public void The_seed_independent_fields_equal_the_summary_schema_independent_declaration()
    {
        var declared = SchemaFields("ks4autumn/summary_schema.json", "independent")
            .Where(field => field != "LAESTAB").ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Empty(declared.Except(SeedKs4AutumnSamples.IndependentFields));
        Assert.Empty(SeedKs4AutumnSamples.IndependentFields.Except(declared));
    }

    private static List<IReadOnlyList<string>> SummaryCsvs(string file)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));
        var summaryCsvs = new List<IReadOnlyList<string>>();
        foreach (var property in json.RootElement.GetProperty("properties").EnumerateObject())
        {
            if (property.Value.TryGetProperty("x-summary-csv", out var list))
                summaryCsvs.Add(list.EnumerateArray().Select(element => element.GetString()!).ToList());
        }
        return summaryCsvs;
    }

    private static List<string> SchemaFields(string file, string summaryCsv)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));
        return json.RootElement.GetProperty("properties").EnumerateObject()
            .Where(property => property.Value.TryGetProperty("x-summary-csv", out var list) &&
                list.EnumerateArray().Any(element => element.GetString() == summaryCsv))
            .Select(property => property.Name)
            .ToList();
    }
}
