using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.WindowManagement.SampleData;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.UnitTests.Ingress;

// Reads every shipped schema, so a new pupil schema is checked with no change here.
public sealed class PupilRecordSchemaTests
{
    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    // Ingress stamps this property on a pupil file, so only a pupil schema declares it.
    private const string PupilFileMarker = "INCLUDED";

    private static readonly SampleSchool School = new("9334290", "123456");

    private static readonly SampleDataGenerators Generators = new(SampleDataGeneratorCatalogue.All);

    private static readonly IReadOnlyList<string> JsonNamesOfPupilRecord =
    [
        .. typeof(PupilRecord).GetProperties()
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .OfType<string>()
    ];

    // A schema is in the folder of its window type.
    private static CheckingWindowType? WindowTypeOf(string file) =>
        Enum.TryParse<CheckingWindowType>(file.Split(Path.DirectorySeparatorChar)[0], ignoreCase: true, out var type)
        && Enum.IsDefined(type)
            ? type
            : null;

    private static IEnumerable<(string File, JObject Schema)> SchemasThatPupilRecordReads()
    {
        foreach (var path in Directory.EnumerateFiles(IngressFolder, "*.json", SearchOption.AllDirectories).Order())
        {
            var file = Path.GetRelativePath(IngressFolder, path);
            if (WindowTypeOf(file) is not { } type || PupilDataBlobClient.RecordTypeFor(type) != typeof(PupilRecord))
                continue;

            var schema = JObject.Parse(File.ReadAllText(path));
            if (schema["properties"]?[PupilFileMarker] is not null)
                yield return (file, schema);
        }
    }

    // PupilRecord reads a JSON name in any case.
    private static IEnumerable<string> PropertiesThatPupilRecordReads(JObject schema) =>
        ((JObject)schema["properties"]!).Properties()
            .Select(property => property.Name)
            .Where(name => JsonNamesOfPupilRecord.Contains(name, StringComparer.OrdinalIgnoreCase));

    private static string Text(string file) => File.ReadAllText(Path.Combine(IngressFolder, file));

    // Looks at the type only: another rule of the schema can still reject the value.
    private static bool AcceptsAnEmptyCell(string file, string property, out JToken written)
    {
        var schema = JSchema.Parse(Text(file));
        var record = new JObject { [property] = string.Empty };
        SchemaTypeConvertor.ApplySchemaTypes(record, schema);

        written = record[property]!;
        var type = schema.Properties[property].Type;
        return type is null
            || type.Value.HasFlag(written.Type == JTokenType.Null ? JSchemaType.Null : JSchemaType.String);
    }

    // A supplier column is one that the sample rows of the schema carry.
    private static IReadOnlyDictionary<string, string> SampleRow(string file, JObject schema)
    {
        var generatorName = schema["x-ingress"]?["sample"]?.Value<string>();
        Assert.False(string.IsNullOrWhiteSpace(generatorName), $"{file} names no sample data generator.");
        var generator = Generators.Find(generatorName!);
        Assert.NotNull(generator);
        return generator.Rows(School, SampleSchemaShape.From(JSchema.Parse(Text(file)))).First();
    }

    public static TheoryData<CheckingWindowType> WindowTypesThatPupilRecordServes()
    {
        var data = new TheoryData<CheckingWindowType>();
        foreach (var type in Enum.GetValues<CheckingWindowType>())
        {
            if (PupilDataBlobClient.RecordTypeFor(type) == typeof(PupilRecord))
                data.Add(type);
        }
        return data;
    }

    public static TheoryData<string, string> EmptyCellsThatASchemaAccepts()
    {
        var data = new TheoryData<string, string>();
        foreach (var (file, schema) in SchemasThatPupilRecordReads())
        {
            foreach (var property in PropertiesThatPupilRecordReads(schema).Where(p => AcceptsAnEmptyCell(file, p, out _)))
                data.Add(file, property);
        }
        return data;
    }

    public static TheoryData<string, string> SupplierColumnsThatASchemaDoesNotAcceptEmpty()
    {
        var data = new TheoryData<string, string>();
        foreach (var (file, schema) in SchemasThatPupilRecordReads())
        {
            var row = SampleRow(file, schema);
            foreach (var property in PropertiesThatPupilRecordReads(schema)
                         .Where(p => row.ContainsKey(p) && !AcceptsAnEmptyCell(file, p, out _)))
                data.Add(file, property);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(WindowTypesThatPupilRecordServes))]
    public void Each_window_type_that_PupilRecord_serves_ships_a_pupil_schema(CheckingWindowType windowType)
    {
        Assert.Contains(SchemasThatPupilRecordReads(), schema => WindowTypeOf(schema.File) == windowType);
    }

    [Theory]
    [MemberData(nameof(EmptyCellsThatASchemaAccepts))]
    public void An_empty_cell_that_a_schema_accepts_is_a_value_that_PupilRecord_reads(string file, string property)
    {
        Assert.True(AcceptsAnEmptyCell(file, property, out var written));
        var json = new JArray(new JObject { [property] = written }).ToString();

        var exception = Record.Exception(() =>
            PupilDataBlobClient.Deserialize(Encoding.UTF8.GetBytes(json), WindowTypeOf(file)!.Value));

        var value = written.Type == JTokenType.Null ? "null" : "empty text";
        Assert.True(exception is null,
            $"{file} accepts an empty {property} cell and writes {value}, which PupilRecord cannot read.");
    }

    [Theory]
    [MemberData(nameof(SupplierColumnsThatASchemaDoesNotAcceptEmpty))]
    public void A_schema_requires_a_supplier_column_that_it_does_not_accept_empty(string file, string property)
    {
        var required = (JObject.Parse(Text(file))["required"] as JArray ?? new JArray()).Select(r => r.Value<string>());

        Assert.Contains(property, required);
    }
}
