using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.WindowManagement.SampleData;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// The rows of each file come from the sample generator that the schema names.
[Collection(nameof(AzuriteCollection))]
public sealed class PupilRecordSchemaIngressTests(AzuriteFixture fixture)
{
    private const string Laestab = "9334290";
    private const string SchoolUrn = "123456";
    private const int RowCount = 3;
    private const int ChangedRow = 1;

    // Row 1 of a file is its header.
    private const int FirstDataRow = 2;

    // Ingress stamps this property on a pupil file, so only a pupil schema declares it.
    private const string PupilFileMarker = "INCLUDED";

    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    private static readonly SampleDataGenerators Generators = new(SampleDataGeneratorCatalogue.All);

    private static readonly IReadOnlyList<string> NamesThatPupilRecordCannotReadAsNull =
    [
        .. typeof(PupilRecord).GetProperties()
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .OfType<string>()
            .Where(name => !PupilRecordReads($$"""[ { "{{name}}": null } ]"""))
    ];

    private static readonly string PupilsBlob =
        CheckingExerciseBlobPaths.DataBlobName(CheckingExerciseType.PupilData, Laestab);

    private readonly BlobServiceClient _blobs = new(fixture.ConnectionString);

    private sealed record Column(string SchemaFile, string Name, bool SchemaAllowsNull);

    private sealed record Run(ValidationProgress Last, BlobContainerClient Container, Guid WindowId);

    private static bool PupilRecordReads(string json)
    {
        try
        {
            JsonSerializer.Deserialize<List<PupilRecord>>(json, PupilDataBlobClient.JsonOptions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A schema is in the folder of its window type.
    private static CheckingWindowType? WindowTypeOf(string file) =>
        Enum.TryParse<CheckingWindowType>(file.Split(Path.DirectorySeparatorChar)[0], ignoreCase: true, out var type)
        && Enum.IsDefined(type)
            ? type
            : null;

    private static IEnumerable<string> SchemaFilesThatPupilRecordReads()
    {
        foreach (var path in Directory.EnumerateFiles(IngressFolder, "*.json", SearchOption.AllDirectories).Order())
        {
            var file = Path.GetRelativePath(IngressFolder, path);
            if (WindowTypeOf(file) is not { } type || PupilDataBlobClient.RecordTypeFor(type) != typeof(PupilRecord))
                continue;

            if (JObject.Parse(File.ReadAllText(path))["properties"]?[PupilFileMarker] is not null)
                yield return file;
        }
    }

    private static List<Dictionary<string, string>> SampleRows(string schemaFile, string schema)
    {
        var json = JObject.Parse(schema);
        var institutionKey = json["x-ingress"]?["institutionKey"]?.Value<string>() ?? "LAESTAB";
        var generatorName = json["x-ingress"]?["sample"]?.Value<string>();
        Assert.False(string.IsNullOrWhiteSpace(generatorName), $"{schemaFile} names no sample data generator.");
        var generator = Generators.Find(generatorName!);
        Assert.NotNull(generator);

        var rows = generator.Rows(new SampleSchool(Laestab, SchoolUrn), SampleSchemaShape.From(JSchema.Parse(schema)))
            .Take(RowCount)
            .Select(row => new Dictionary<string, string>(row, StringComparer.Ordinal) { [institutionKey] = Laestab })
            .ToList();
        Assert.Equal(RowCount, rows.Count);
        return rows;
    }

    // A supplier column is one that the sample rows of the schema carry.
    private static IEnumerable<Column> SupplierColumnsThatPupilRecordCannotReadAsNull()
    {
        foreach (var file in SchemaFilesThatPupilRecordReads())
        {
            var schema = File.ReadAllText(Path.Combine(IngressFolder, file));
            var properties = JObject.Parse(schema)["properties"]!;
            var names = SampleRows(file, schema)[0].Keys
                .Where(key => NamesThatPupilRecordCannotReadAsNull.Contains(key, StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal);
            foreach (var name in names)
            {
                var allowsNull = properties[name]?["type"] is JArray types && types.Any(t => t.Value<string>() == "null");
                yield return new Column(file, name, allowsNull);
            }
        }
    }

    public static TheoryData<string> SchemasThatPupilRecordReads()
    {
        var data = new TheoryData<string>();
        foreach (var file in SchemaFilesThatPupilRecordReads())
            data.Add(file);
        return data;
    }

    public static TheoryData<string, string> ColumnsThatTheSchemaDoesNotAllowToBeNull()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in SupplierColumnsThatPupilRecordCannotReadAsNull().Where(c => !c.SchemaAllowsNull))
            data.Add(column.SchemaFile, column.Name);
        return data;
    }

    public static TheoryData<string, string> ColumnsThatTheSchemaAllowsToBeNull()
    {
        var data = new TheoryData<string, string>();
        foreach (var column in SupplierColumnsThatPupilRecordCannotReadAsNull().Where(c => c.SchemaAllowsNull))
            data.Add(column.SchemaFile, column.Name);
        return data;
    }

    private static string Checksum(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static string Quote(string cell) => $"\"{cell.Replace("\"", "\"\"")}\"";

    private static string Csv(IReadOnlyList<Dictionary<string, string>> rows)
    {
        var columns = rows.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal).ToList();
        var lines = new List<string> { string.Join(',', columns.Select(Quote)) };
        lines.AddRange(rows.Select(row =>
            string.Join(',', columns.Select(column => Quote(row.GetValueOrDefault(column, string.Empty))))));
        return string.Join('\n', lines) + "\n";
    }

    private async Task<Run> ValidateAsync(string schemaFile, Action<List<Dictionary<string, string>>>? change = null)
    {
        var schema = await File.ReadAllTextAsync(Path.Combine(IngressFolder, schemaFile));
        var json = JObject.Parse(schema);

        var rows = SampleRows(schemaFile, schema);
        change?.Invoke(rows);
        var csv = Csv(rows);

        var windowId = Guid.NewGuid();
        var container = _blobs.GetBlobContainerClient(windowId.ToString());
        await container.CreateIfNotExistsAsync();
        foreach (var (path, content) in new[] { ("ingress/data.csv", csv), ("schema/data.json", schema) })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            await container.GetBlobClient(path).UploadAsync(stream, overwrite: true);
        }

        // A schema whose inclusion rule cannot decide needs its slot to say whether the file is included.
        bool? included = json["x-ingress"]?["inclusion"]?["included"] is null ? true : null;

        var processor = new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
            new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, Generators, Options.Create(new IngressValidationOptions()));
        IReadOnlyList<IngressDataset> datasets =
            [new("data", "data.csv", Checksum(csv), "data.json", Checksum(schema), included)];

        ValidationProgress? last = null;
        await foreach (var progress in processor.ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets))
            last = progress;

        Assert.NotNull(last);
        return new Run(last, container, windowId);
    }

    private static async Task<string> ErrorLogAsync(Run run)
    {
        var log = run.Container.GetBlobClient(
            CheckingExerciseBlobPaths.ErrorLogBlobName(CheckingExerciseType.PupilData, run.WindowId));
        Assert.True(await log.ExistsAsync());
        return (await log.DownloadContentAsync()).Value.Content.ToString();
    }

    [Theory]
    [MemberData(nameof(ColumnsThatTheSchemaDoesNotAllowToBeNull))]
    public async Task A_file_with_an_empty_cell_fails_validation_and_the_error_names_the_row(string schemaFile, string column)
    {
        var run = await ValidateAsync(schemaFile, rows => rows[ChangedRow][column] = string.Empty);

        Assert.True(run.Last.IsError, run.Last.Message);
        Assert.Contains($"Row {ChangedRow + FirstDataRow}, {column}: ", await ErrorLogAsync(run));
        Assert.False(await run.Container.GetBlobClient(PupilsBlob).ExistsAsync());
    }

    [Theory]
    [MemberData(nameof(ColumnsThatTheSchemaAllowsToBeNull))]
    public async Task A_file_with_an_empty_cell_that_the_schema_allows_is_published_and_PupilRecord_cannot_read_it(string schemaFile, string column)
    {
        var run = await ValidateAsync(schemaFile, rows => rows[ChangedRow][column] = string.Empty);

        Assert.False(run.Last.IsError, run.Last.Message);
        var blob = run.Container.GetBlobClient(PupilsBlob);
        Assert.True(await blob.ExistsAsync());
        var content = (await blob.DownloadContentAsync()).Value.Content.ToArray();
        Assert.Throws<JsonException>(() => PupilDataBlobClient.Deserialize(content, WindowTypeOf(schemaFile)!.Value));
    }

    [Theory]
    [MemberData(nameof(SchemasThatPupilRecordReads))]
    public async Task A_file_with_a_value_in_each_cell_is_published_and_PupilRecord_reads_it(string schemaFile)
    {
        var run = await ValidateAsync(schemaFile);

        Assert.False(run.Last.IsError, run.Last.Message);
        var blob = run.Container.GetBlobClient(PupilsBlob);
        Assert.True(await blob.ExistsAsync());
        var pupils = PupilDataBlobClient.Deserialize(
            (await blob.DownloadContentAsync()).Value.Content.ToMemory().Span, WindowTypeOf(schemaFile)!.Value);
        Assert.Equal(RowCount, pupils.Count);
        Assert.All(pupils, pupil =>
            Assert.Equal(long.Parse(SchoolUrn, CultureInfo.InvariantCulture), Assert.IsType<PupilRecord>(pupil).Urn));
    }
}
