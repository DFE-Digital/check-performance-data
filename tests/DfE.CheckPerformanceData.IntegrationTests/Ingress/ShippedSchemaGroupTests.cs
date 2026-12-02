using System.Text.Json;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// A schema that declares x-display.groups and breaks a group rule is shown ungrouped. That keeps
// every field on the page, but it loses the headings with no error. These tests read every shipped
// schema, so a group typo fails here. They check the rules, not which groups a schema has.
public sealed class ShippedSchemaGroupTests
{
    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    public static TheoryData<string> GroupedSchemas()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(IngressFolder, "*_schema.json", SearchOption.AllDirectories))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            if (json.RootElement.TryGetProperty("x-display", out var display) &&
                display.ValueKind == JsonValueKind.Object && display.TryGetProperty("groups", out _))
                data.Add(Path.GetRelativePath(IngressFolder, file));
        }
        return data;
    }

    [Fact]
    public void At_least_one_shipped_schema_declares_groups()
    {
        Assert.NotEmpty(GroupedSchemas());
    }

    [Theory]
    [MemberData(nameof(GroupedSchemas))]
    public void A_grouped_schema_is_shown_grouped(string file)
    {
        var dataset = Parse(file);

        Assert.NotEmpty(dataset.Groups);
    }

    [Theory]
    [MemberData(nameof(GroupedSchemas))]
    public void Each_declared_group_has_a_visible_field(string file)
    {
        var dataset = Parse(file);

        Assert.All(dataset.Groups, group => Assert.Contains(dataset.Columns, c => c.Group == group.Key));
    }

    // The identifiers with no group show above the first heading, so every ungrouped field sits
    // before the first grouped one, and an ungrouped field never names a sub-group.
    [Theory]
    [MemberData(nameof(GroupedSchemas))]
    public void The_ungrouped_fields_of_a_grouped_schema_come_before_the_first_group(string file)
    {
        var dataset = Parse(file);
        var lead = 0;
        while (lead < dataset.Columns.Count && dataset.Columns[lead].Group is null) lead++;

        Assert.All(dataset.Columns.Skip(lead), c => Assert.NotNull(c.Group));
        Assert.All(dataset.Columns.Take(lead), c => Assert.Null(c.SubGroup));
    }

    // A group that declares sub-groups needs every one of its fields to name a declared
    // sub-group, and each declared sub-group needs a field. Then a typo cannot hide a field or
    // leave an empty sub-heading.
    [Theory]
    [MemberData(nameof(GroupedSchemas))]
    public void Every_field_of_a_sub_grouped_group_names_a_declared_sub_group(string file)
    {
        var dataset = Parse(file);
        foreach (var group in dataset.Groups.Where(g => g.Subgroups.Count > 0))
        {
            var subKeys = group.Subgroups.Select(s => s.Key).ToHashSet();
            var fields = dataset.Columns.Where(c => c.Group == group.Key).ToList();

            Assert.All(fields, c => Assert.Contains(c.SubGroup, subKeys));
            Assert.All(group.Subgroups, s => Assert.Contains(fields, c => c.SubGroup == s.Key));
        }
    }

    private static ExerciseDataset Parse(string file)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));
        return new ExerciseDisplayService().ParseDefinition(file, null, json.RootElement);
    }
}
