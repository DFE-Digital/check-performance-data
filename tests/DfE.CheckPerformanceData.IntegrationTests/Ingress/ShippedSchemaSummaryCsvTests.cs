using System.Text.Json;
using DfE.CheckPerformanceData.Web.Seeding;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// A schema that declares x-reports names, for each field, the reports the field sits in: state,
// independent, fe-college or non-maintained-special. A field without x-reports sits in every
// report. These tests read every shipped schema, so a typo in a report key fails here. They check
// the rules, not which reports a schema declares.
public sealed class ShippedSchemaReportTests
{
    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    private static readonly string[] ReportKeys =
        ["state", "independent", "fe-college", "non-maintained-special"];

    public static TheoryData<string> ReportingSchemas()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(IngressFolder, "*_schema.json", SearchOption.AllDirectories))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            if (json.RootElement.TryGetProperty("properties", out var properties))
            {
                foreach (var property in properties.EnumerateObject())
                {
                    if (property.Value.TryGetProperty("x-reports", out _))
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
    public void At_least_one_shipped_schema_declares_reports()
    {
        Assert.NotEmpty(ReportingSchemas());
    }

    [Theory]
    [MemberData(nameof(ReportingSchemas))]
    public void A_reporting_schema_uses_only_the_report_keys(string file)
    {
        Assert.All(Reports(file), reports => Assert.All(reports, report => Assert.Contains(report, ReportKeys)));
    }

    [Theory]
    [MemberData(nameof(ReportingSchemas))]
    public void A_reporting_field_names_a_non_empty_list_that_contains_state(string file)
    {
        Assert.All(Reports(file), reports =>
        {
            Assert.NotEmpty(reports);
            Assert.Contains("state", reports);
        });
    }

    // The dev seed blanks every field of the independent school's row that is not in the
    // independent report, so the two must name the same fields. LAESTAB is the row key; the seed
    // always gives it a value, so it sits outside the set.
    [Fact]
    public void The_seed_independent_fields_equal_the_summary_schema_independent_declaration()
    {
        var declared = SchemaFields("ks4autumn/summary_schema.json", "independent")
            .Where(field => field != "LAESTAB").ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Empty(declared.Except(SeedKs4AutumnSamples.IndependentFields));
        Assert.Empty(SeedKs4AutumnSamples.IndependentFields.Except(declared));
    }

    private static List<IReadOnlyList<string>> Reports(string file)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));
        var reports = new List<IReadOnlyList<string>>();
        foreach (var property in json.RootElement.GetProperty("properties").EnumerateObject())
        {
            if (property.Value.TryGetProperty("x-reports", out var list))
                reports.Add(list.EnumerateArray().Select(element => element.GetString()!).ToList());
        }
        return reports;
    }

    private static List<string> SchemaFields(string file, string report)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));
        return json.RootElement.GetProperty("properties").EnumerateObject()
            .Where(property => property.Value.TryGetProperty("x-reports", out var list) &&
                list.EnumerateArray().Any(element => element.GetString() == report))
            .Select(property => property.Name)
            .ToList();
    }
}
