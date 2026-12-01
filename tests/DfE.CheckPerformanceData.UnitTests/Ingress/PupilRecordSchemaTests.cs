using System.Reflection;
using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using Newtonsoft.Json.Linq;

namespace DfE.CheckPerformanceData.UnitTests.Ingress;

// #989: PupilRecord reads URN as a number that cannot be null. A schema that lets URN be null
// publishes a file that no school can open. These tests read every shipped schema, so a new pupil
// schema is checked with no change here. They pin no window's content.
public sealed class PupilRecordSchemaTests
{
    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    // Ingress stamps this property on a pupil file, so only a pupil schema declares it.
    private const string PupilFileMarker = "INCLUDED";

    private static readonly string Urn = typeof(PupilRecord)
        .GetProperty(nameof(PupilRecord.Urn))!
        .GetCustomAttribute<JsonPropertyNameAttribute>()!.Name;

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

    public static TheoryData<string> PupilSchemaFiles()
    {
        var data = new TheoryData<string>();
        foreach (var (file, _) in SchemasThatPupilRecordReads())
            data.Add(file);
        return data;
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

    private static JObject Schema(string file) => JObject.Parse(File.ReadAllText(Path.Combine(IngressFolder, file)));

    [Theory]
    [MemberData(nameof(WindowTypesThatPupilRecordServes))]
    public void Each_window_type_that_PupilRecord_serves_ships_a_pupil_schema(CheckingWindowType windowType)
    {
        Assert.Contains(SchemasThatPupilRecordReads(), schema => WindowTypeOf(schema.File) == windowType);
    }

    [Theory]
    [MemberData(nameof(PupilSchemaFiles))]
    public void A_schema_that_PupilRecord_reads_declares_URN_as_an_integer_that_cannot_be_null(string file)
    {
        var type = Schema(file)["properties"]?[Urn]?["type"];

        Assert.NotNull(type);
        var types = type is JArray list
            ? list.Select(t => t.Value<string>()).ToList()
            : new List<string?> { type.Value<string>() };
        Assert.Equal(new[] { "integer" }, types);
    }

    [Theory]
    [MemberData(nameof(PupilSchemaFiles))]
    public void A_schema_that_PupilRecord_reads_requires_URN(string file)
    {
        var required = (Schema(file)["required"] as JArray ?? new JArray()).Select(r => r.Value<string>());

        Assert.Contains(Urn, required);
    }
}
