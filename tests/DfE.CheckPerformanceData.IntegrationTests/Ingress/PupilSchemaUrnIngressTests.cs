using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// #989: a pupil file with an empty URN must fail validation, because PupilRecord cannot read it.
// The tests read every shipped schema that PupilRecord reads. The rows of each file come from the
// sample generator that the schema names, so the tests pin no window's content.
[Collection(nameof(AzuriteCollection))]
public sealed class PupilSchemaUrnIngressTests(AzuriteFixture fixture)
{
    private const string Laestab = "9334290";
    private const string SchoolUrn = "123456";
    private const int RowCount = 3;
    private const int RowWithNoUrn = 1;

    // Ingress stamps this property on a pupil file, so only a pupil schema declares it.
    private const string PupilFileMarker = "INCLUDED";

    private static readonly string IngressFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Ingress");

    private static readonly string Urn = typeof(PupilRecord)
        .GetProperty(nameof(PupilRecord.Urn))!
        .GetCustomAttribute<JsonPropertyNameAttribute>()!.Name;

    private static readonly string PupilsBlob =
        CheckingExerciseBlobPaths.DataBlobName(CheckingExerciseType.PupilData, Laestab);

    private readonly BlobServiceClient _blobs = new(fixture.ConnectionString);

    // A schema is in the folder of its window type.
    private static CheckingWindowType? WindowTypeOf(string file) =>
        Enum.TryParse<CheckingWindowType>(file.Split(Path.DirectorySeparatorChar)[0], ignoreCase: true, out var type)
        && Enum.IsDefined(type)
            ? type
            : null;

    public static TheoryData<string> SchemasThatPupilRecordReads()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(IngressFolder, "*.json", SearchOption.AllDirectories).Order())
        {
            var file = Path.GetRelativePath(IngressFolder, path);
            if (WindowTypeOf(file) is not { } type || PupilDataBlobClient.RecordTypeFor(type) != typeof(PupilRecord))
                continue;

            if (JObject.Parse(File.ReadAllText(path))["properties"]?[PupilFileMarker] is not null)
                data.Add(file);
        }
        return data;
    }

    private sealed record Run(ValidationProgress Last, BlobContainerClient Container, Guid WindowId);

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

    private async Task<Run> ValidateAsync(string schemaFile, bool emptyUrn)
    {
        var schema = await File.ReadAllTextAsync(Path.Combine(IngressFolder, schemaFile));
        var json = JObject.Parse(schema);
        var institutionKey = json["x-ingress"]?["institutionKey"]?.Value<string>() ?? "LAESTAB";
        var generators = new SampleDataGenerators(SampleDataGeneratorCatalogue.All);

        var generatorName = json["x-ingress"]?["sample"]?.Value<string>();
        Assert.False(string.IsNullOrWhiteSpace(generatorName), $"{schemaFile} names no sample data generator.");
        var generator = generators.Find(generatorName!);
        Assert.NotNull(generator);

        var rows = generator.Rows(new SampleSchool(Laestab, SchoolUrn), SampleSchemaShape.From(JSchema.Parse(schema)))
            .Take(RowCount)
            .Select(row => new Dictionary<string, string>(row, StringComparer.Ordinal) { [institutionKey] = Laestab })
            .ToList();
        Assert.Equal(RowCount, rows.Count);
        if (emptyUrn)
            rows[RowWithNoUrn][Urn] = string.Empty;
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
            new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, generators);
        IReadOnlyList<IngressDataset> datasets =
            [new("data", "data.csv", Checksum(csv), "data.json", Checksum(schema), included)];

        ValidationProgress? last = null;
        await foreach (var progress in processor.ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets))
            last = progress;

        Assert.NotNull(last);
        return new Run(last, container, windowId);
    }

    [Theory]
    [MemberData(nameof(SchemasThatPupilRecordReads))]
    public async Task A_file_with_an_empty_URN_fails_validation_and_the_error_names_the_row(string schemaFile)
    {
        var run = await ValidateAsync(schemaFile, emptyUrn: true);

        Assert.True(run.Last.IsError, run.Last.Message);
        var log = run.Container.GetBlobClient(
            CheckingExerciseBlobPaths.ErrorLogBlobName(CheckingExerciseType.PupilData, run.WindowId));
        Assert.True(await log.ExistsAsync());
        Assert.Contains($"[{RowWithNoUrn}].{Urn}", (await log.DownloadContentAsync()).Value.Content.ToString());
        Assert.False(await run.Container.GetBlobClient(PupilsBlob).ExistsAsync());
    }

    [Theory]
    [MemberData(nameof(SchemasThatPupilRecordReads))]
    public async Task A_file_with_a_URN_in_each_row_is_published_and_PupilRecord_reads_it(string schemaFile)
    {
        var run = await ValidateAsync(schemaFile, emptyUrn: false);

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
