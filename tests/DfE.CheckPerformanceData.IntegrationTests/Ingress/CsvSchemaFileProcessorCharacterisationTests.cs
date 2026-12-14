using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// These tests pin the output of the ingress for input shapes that a change to how the processor
// reads, groups or spools rows must not alter. They use made-up rows only.
[Collection(nameof(AzuriteCollection))]
public sealed class CsvSchemaFileProcessorCharacterisationTests(AzuriteFixture fixture)
{
    private readonly BlobServiceClient _blobs = new(fixture.ConnectionString);

    private const string SchoolA = "8604070";
    private const string SchoolB = "8604071";
    private const string SchoolC = "8604072";

    private const string Schema = """
    {
      "type": "object",
      "properties": {
        "Id":       { "type": ["string", "null"] },
        "SURNAME":  { "type": ["string", "null"] },
        "LAESTAB":  { "type": ["string", "null"] }
      }
    }
    """;

    private static string Checksum(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static string Csv(params (string Surname, string Laestab)[] rows)
        => "SURNAME,LAESTAB\n" + string.Concat(rows.Select(r => $"{r.Surname},{r.Laestab}\n"));

    private async Task<BlobContainerClient> SeedAsync(Guid windowId, params (string Path, string Content)[] files)
    {
        var container = _blobs.GetBlobContainerClient(windowId.ToString());
        await container.CreateIfNotExistsAsync();
        foreach (var (path, content) in files)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            await container.GetBlobClient(path).UploadAsync(stream, overwrite: true);
        }
        return container;
    }

    private static IngressDataset Dataset(string name, string csv, string schema = Schema, bool? included = null)
        => new(name, $"{name}.csv", Checksum(csv), $"{name}.json", Checksum(schema), Included: included);

    private async Task<(List<ValidationProgress> Progress, BlobContainerClient Container)> RunAsync(
        string csv, string schema = Schema)
    {
        var windowId = Guid.NewGuid();
        var container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", schema));
        var progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv, schema)]));
        return (progress, container);
    }

    private static async Task<List<ValidationProgress>> DrainAsync(IAsyncEnumerable<ValidationProgress> stream)
    {
        List<ValidationProgress> all = [];
        await foreach (var p in stream) all.Add(p);
        return all;
    }

    private static async Task<JArray?> ReadAsync(BlobContainerClient container, string school)
    {
        var blob = container.GetBlobClient($"data/{school}_pupils.json");
        if (!await blob.ExistsAsync()) return null;
        return JArray.Parse((await blob.DownloadContentAsync()).Value.Content.ToString());
    }

    // The Id is random for each run, so a comparison leaves it out.
    private static string Normalise(JArray? pupils)
    {
        Assert.NotNull(pupils);
        foreach (var pupil in pupils.Children<JObject>()) pupil.Remove("Id");
        return pupils.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static async Task<Dictionary<string, string>> SnapshotAsync(BlobContainerClient container, params string[] schools)
    {
        Dictionary<string, string> snapshot = [];
        foreach (var school in schools) snapshot[school] = Normalise(await ReadAsync(container, school));
        return snapshot;
    }

    private static async Task<List<string>> BlobNamesAsync(BlobContainerClient container)
    {
        List<string> names = [];
        await foreach (var blob in container.GetBlobsAsync()) names.Add(blob.Name);
        return names;
    }

    private static bool IsDataBlob(string name) => name.StartsWith("data/", StringComparison.Ordinal);

    [Fact]
    public async Task An_unsorted_file_gives_the_same_output_as_a_sorted_file()
    {
        var sorted = Csv(("A1", SchoolA), ("A2", SchoolA), ("A3", SchoolA), ("B1", SchoolB), ("B2", SchoolB), ("C1", SchoolC));
        var shuffled = Csv(("B1", SchoolB), ("A1", SchoolA), ("C1", SchoolC), ("A2", SchoolA), ("B2", SchoolB), ("A3", SchoolA));

        var (sortedProgress, sortedContainer) = await RunAsync(sorted);
        var (shuffledProgress, shuffledContainer) = await RunAsync(shuffled);

        Assert.False(sortedProgress[^1].IsError, sortedProgress[^1].Message);
        Assert.False(shuffledProgress[^1].IsError, shuffledProgress[^1].Message);
        Assert.Equal(
            await SnapshotAsync(sortedContainer, SchoolA, SchoolB, SchoolC),
            await SnapshotAsync(shuffledContainer, SchoolA, SchoolB, SchoolC));
        Assert.Equal(
            (await BlobNamesAsync(sortedContainer)).Where(IsDataBlob).Order(),
            (await BlobNamesAsync(shuffledContainer)).Where(IsDataBlob).Order());
    }

    [Fact]
    public async Task The_rows_of_a_school_that_is_split_across_the_file_stay_in_file_order()
    {
        var csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA), ("C1", SchoolC), ("B2", SchoolB), ("A3", SchoolA));

        var (progress, container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(["A1", "A2", "A3"], (await ReadAsync(container, SchoolA))!.Select(p => p["SURNAME"]!.Value<string>()));
        Assert.Equal(["B1", "B2"], (await ReadAsync(container, SchoolB))!.Select(p => p["SURNAME"]!.Value<string>()));
        Assert.Equal(6, progress[^1].RecordsRead);
    }

    [Fact]
    public async Task Rows_with_a_blank_institution_key_are_grouped_together_under_the_empty_key()
    {
        var csv = Csv(("Smith", ""), ("Jones", ""));

        var (progress, container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(["Smith", "Jones"], (await ReadAsync(container, string.Empty))!.Select(p => p["SURNAME"]!.Value<string>()));
    }

    [Fact]
    public async Task A_field_with_a_quoted_line_break_is_kept_whole()
    {
        var csv = "SURNAME,LAESTAB\n\"Smith\nJones, Jr\"," + SchoolA + "\nBrown," + SchoolA + "\n";

        var (progress, container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(2, progress[^1].RecordsRead);
        var surnames = (await ReadAsync(container, SchoolA))!.Select(p => p["SURNAME"]!.Value<string>()).ToList();
        Assert.Equal(2, surnames.Count);
        Assert.Equal("Smith", surnames[0]!.Split('\n', '\r')[0]);
        Assert.Contains("Jones, Jr", surnames[0]);
        Assert.Equal("Brown", surnames[1]);
    }

    [Fact]
    public async Task Three_datasets_merge_into_one_blob_per_school_in_dataset_order()
    {
        var windowId = Guid.NewGuid();
        var first = Csv(("First1", SchoolB), ("First2", SchoolA));
        var second = Csv(("Second1", SchoolA), ("Second2", SchoolA));
        var third = Csv(("Third1", SchoolB), ("Third2", SchoolA));
        var container = await SeedAsync(windowId,
            ("ingress/first.csv", first), ("ingress/second.csv", second), ("ingress/third.csv", third),
            ("schema/first.json", Schema), ("schema/second.json", Schema), ("schema/third.json", Schema));

        var progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData,
                [Dataset("first", first), Dataset("second", second), Dataset("third", third)]));

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(6, progress[^1].RecordsRead);
        Assert.Equal(["First2", "Second1", "Second2", "Third2"],
            (await ReadAsync(container, SchoolA))!.Select(p => p["SURNAME"]!.Value<string>()));
        Assert.Equal(["First1", "Third1"],
            (await ReadAsync(container, SchoolB))!.Select(p => p["SURNAME"]!.Value<string>()));
    }

    [Fact]
    public async Task A_failure_in_a_later_dataset_writes_nothing_for_any_dataset()
    {
        const string strictSchema = """
        {
          "type": "object",
          "properties": {
            "SURNAME":  { "type": "integer" },
            "LAESTAB":  { "type": ["string", "null"] }
          }
        }
        """;
        var windowId = Guid.NewGuid();
        var first = Csv(("First1", SchoolA));
        var second = Csv(("Second1", SchoolA));
        var container = await SeedAsync(windowId,
            ("ingress/first.csv", first), ("ingress/second.csv", second),
            ("schema/first.json", Schema), ("schema/second.json", strictSchema));

        var progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData,
                [Dataset("first", first), Dataset("second", second, strictSchema)]));

        Assert.True(progress[^1].IsError);
        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_progress_messages_and_counts_follow_the_documented_sequence()
    {
        var csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA));

        var (progress, _) = await RunAsync(csv);

        Assert.All(progress, p => Assert.False(p.IsError, p.Message));
        Assert.Equal(["Checksums", "Counting"], progress.Select(p => p.Phase).Distinct().Take(2));
        Assert.Contains(progress, p => p.Phase == "Counting" && p.Message.StartsWith("3 records found", StringComparison.Ordinal));

        var validated = progress.Where(p => p.Message.StartsWith("Validated ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, validated.Count); // one step for each school
        Assert.Equal([2, 3], validated.Select(p => p.RecordsProcessed).Order());
        Assert.All(validated, p => Assert.Equal(3, p.RecordsRead));

        var last = progress[^1];
        Assert.True(last.IsComplete);
        Assert.Equal(3, last.RecordsRead);
        Assert.Equal(3, last.RecordsProcessed);
        Assert.Contains("2 file(s) written from 3 records", last.Message);
    }

    [Fact]
    public async Task A_file_with_a_wrong_column_count_fails_in_parsing_and_writes_nothing()
    {
        var csv = "SURNAME,LAESTAB\nA1," + SchoolA + "\nA2\n";
        var capture = new IngressSummaryCapture(Guid.NewGuid(), Guid.NewGuid(), [Dataset("pupils", csv)], DateTime.UtcNow);
        var windowId = Guid.NewGuid();
        var container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));

        var progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)], summaryCapture: capture));

        Assert.True(progress[^1].IsError);
        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_run_writes_nothing()
    {
        var csv = Csv(("A1", SchoolA), ("B1", SchoolB));
        var windowId = Guid.NewGuid();
        var container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await DrainAsync(
            new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                    new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
                .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)],
                    cancellationToken: cts.Token)));

        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }
}
