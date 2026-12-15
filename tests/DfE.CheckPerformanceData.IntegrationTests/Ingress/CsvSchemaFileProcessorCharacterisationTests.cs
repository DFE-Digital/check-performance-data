using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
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
        BlobContainerClient container = _blobs.GetBlobContainerClient(windowId.ToString());
        await container.CreateIfNotExistsAsync();
        foreach ((string path, string content) in files)
        {
            using MemoryStream stream = new(Encoding.UTF8.GetBytes(content));
            await container.GetBlobClient(path).UploadAsync(stream, overwrite: true);
        }
        return container;
    }

    private static IngressDataset Dataset(string name, string csv, string schema = Schema, bool? included = null)
        => new(name, $"{name}.csv", Checksum(csv), $"{name}.json", Checksum(schema), Included: included);

    private async Task<(List<ValidationProgress> Progress, BlobContainerClient Container)> RunAsync(
        string csv, string schema = Schema)
    {
        Guid windowId = Guid.NewGuid();
        BlobContainerClient container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", schema));
        List<ValidationProgress> progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv, schema)]));
        return (progress, container);
    }

    private static async Task<List<ValidationProgress>> DrainAsync(IAsyncEnumerable<ValidationProgress> stream)
    {
        List<ValidationProgress> all = [];
        await foreach (ValidationProgress p in stream) all.Add(p);
        return all;
    }

    private static async Task<JArray?> ReadAsync(BlobContainerClient container, string school)
    {
        BlobClient blob = container.GetBlobClient($"data/{school}_pupils.json");
        if (!await blob.ExistsAsync()) return null;
        return JArray.Parse((await blob.DownloadContentAsync()).Value.Content.ToString());
    }

    // The Id is random for each run, so a comparison leaves it out.
    private static string Normalise(JArray? pupils)
    {
        Assert.NotNull(pupils);
        foreach (JObject pupil in pupils.Children<JObject>()) pupil.Remove("Id");
        return pupils.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static async Task<Dictionary<string, string>> SnapshotAsync(BlobContainerClient container, params string[] schools)
    {
        Dictionary<string, string> snapshot = [];
        foreach (string school in schools) snapshot[school] = Normalise(await ReadAsync(container, school));
        return snapshot;
    }

    private static async Task<List<string>> BlobNamesAsync(BlobContainerClient container)
    {
        List<string> names = [];
        await foreach (BlobItem blob in container.GetBlobsAsync()) names.Add(blob.Name);
        return names;
    }

    private static bool IsDataBlob(string name) => name.StartsWith("data/", StringComparison.Ordinal);

    [Fact]
    public async Task An_unsorted_file_gives_the_same_output_as_a_sorted_file()
    {
        string sorted = Csv(("A1", SchoolA), ("A2", SchoolA), ("A3", SchoolA), ("B1", SchoolB), ("B2", SchoolB), ("C1", SchoolC));
        string shuffled = Csv(("B1", SchoolB), ("A1", SchoolA), ("C1", SchoolC), ("A2", SchoolA), ("B2", SchoolB), ("A3", SchoolA));

        (List<ValidationProgress> sortedProgress, BlobContainerClient sortedContainer) = await RunAsync(sorted);
        (List<ValidationProgress> shuffledProgress, BlobContainerClient shuffledContainer) = await RunAsync(shuffled);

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
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA), ("C1", SchoolC), ("B2", SchoolB), ("A3", SchoolA));

        (List<ValidationProgress> progress, BlobContainerClient container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(["A1", "A2", "A3"], (await ReadAsync(container, SchoolA))!.Select(p => p["SURNAME"]!.Value<string>()));
        Assert.Equal(["B1", "B2"], (await ReadAsync(container, SchoolB))!.Select(p => p["SURNAME"]!.Value<string>()));
        Assert.Equal(6, progress[^1].RecordsRead);
    }

    [Fact]
    public async Task Rows_with_a_blank_institution_key_are_grouped_together_under_the_empty_key()
    {
        string csv = Csv(("Smith", ""), ("Jones", ""));

        (List<ValidationProgress> progress, BlobContainerClient container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(["Smith", "Jones"], (await ReadAsync(container, string.Empty))!.Select(p => p["SURNAME"]!.Value<string>()));
    }

    [Fact]
    public async Task A_field_with_a_quoted_line_break_is_kept_whole()
    {
        string csv = "SURNAME,LAESTAB\n\"Smith\nJones, Jr\"," + SchoolA + "\nBrown," + SchoolA + "\n";

        (List<ValidationProgress> progress, BlobContainerClient container) = await RunAsync(csv);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal(2, progress[^1].RecordsRead);
        List<string?> surnames = (await ReadAsync(container, SchoolA))!.Select(p => p["SURNAME"]!.Value<string>()).ToList();
        Assert.Equal(2, surnames.Count);
        Assert.Equal("Smith", surnames[0]!.Split('\n', '\r')[0]);
        Assert.Contains("Jones, Jr", surnames[0]);
        Assert.Equal("Brown", surnames[1]);
    }

    [Fact]
    public async Task Three_datasets_merge_into_one_blob_per_school_in_dataset_order()
    {
        Guid windowId = Guid.NewGuid();
        string first = Csv(("First1", SchoolB), ("First2", SchoolA));
        string second = Csv(("Second1", SchoolA), ("Second2", SchoolA));
        string third = Csv(("Third1", SchoolB), ("Third2", SchoolA));
        BlobContainerClient container = await SeedAsync(windowId,
            ("ingress/first.csv", first), ("ingress/second.csv", second), ("ingress/third.csv", third),
            ("schema/first.json", Schema), ("schema/second.json", Schema), ("schema/third.json", Schema));

        List<ValidationProgress> progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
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
        Guid windowId = Guid.NewGuid();
        string first = Csv(("First1", SchoolA));
        string second = Csv(("Second1", SchoolA));
        BlobContainerClient container = await SeedAsync(windowId,
            ("ingress/first.csv", first), ("ingress/second.csv", second),
            ("schema/first.json", Schema), ("schema/second.json", strictSchema));

        List<ValidationProgress> progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData,
                [Dataset("first", first), Dataset("second", second, strictSchema)]));

        Assert.True(progress[^1].IsError);
        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_progress_messages_and_counts_follow_the_documented_sequence()
    {
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA));

        (List<ValidationProgress> progress, _) = await RunAsync(csv);

        Assert.All(progress, p => Assert.False(p.IsError, p.Message));
        Assert.Equal(["Checksums", "Counting"], progress.Select(p => p.Phase).Distinct().Take(2));
        Assert.Contains(progress, p => p.Phase == "Counting" && p.Message.StartsWith("3 records found", StringComparison.Ordinal));

        List<ValidationProgress> validated = progress.Where(p => p.Message.StartsWith("Validated ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, validated.Count); // one step for each school
        Assert.Equal([2, 3], validated.Select(p => p.RecordsProcessed).Order());
        Assert.All(validated, p => Assert.Equal(3, p.RecordsRead));

        ValidationProgress last = progress[^1];
        Assert.True(last.IsComplete);
        Assert.Equal(3, last.RecordsRead);
        Assert.Equal(3, last.RecordsProcessed);
        Assert.Contains("2 file(s) written from 3 records", last.Message);
    }

    [Fact]
    public async Task A_file_with_a_wrong_column_count_fails_in_parsing_and_writes_nothing()
    {
        string csv = "SURNAME,LAESTAB\nA1," + SchoolA + "\nA2\n";
        IngressSummaryCapture capture = new IngressSummaryCapture(Guid.NewGuid(), Guid.NewGuid(), [Dataset("pupils", csv)], DateTime.UtcNow);
        Guid windowId = Guid.NewGuid();
        BlobContainerClient container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));

        List<ValidationProgress> progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)], summaryCapture: capture));

        Assert.True(progress[^1].IsError);
        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_run_writes_nothing()
    {
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB));
        Guid windowId = Guid.NewGuid();
        BlobContainerClient container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await DrainAsync(
            new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                    new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
                .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)],
                    cancellationToken: cts.Token)));

        Assert.DoesNotContain(await BlobNamesAsync(container), name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    private const string StrictSchema = """
    {
      "type": "object",
      "properties": {
        "SURNAME":  { "type": "integer" },
        "LAESTAB":  { "type": ["string", "null"] }
      }
    }
    """;

    private CsvSchemaFileProcessor Processor()
        => new(NullLogger<CsvSchemaFileProcessor>.Instance,
            new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]));

    private async Task<List<string>> WorkspaceContainersAsync()
    {
        List<string> names = [];
        await foreach (BlobContainerItem item in _blobs.GetBlobContainersAsync(prefix: IngressWorkspace.ContainerPrefix))
        {
            names.Add(item.Name);
        }

        return names;
    }

    [Fact]
    public async Task A_run_writes_nothing_to_the_host_temporary_directory()
    {
        // Path.GetTempPath reads TMPDIR on Unix, so an empty folder shows any file the run writes.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string hostTemp = Path.Combine(Path.GetTempPath(), "cpd-host-temp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hostTemp);
        string? previous = Environment.GetEnvironmentVariable("TMPDIR");
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA));
        Guid windowId = Guid.NewGuid();
        await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));

        try
        {
            Environment.SetEnvironmentVariable("TMPDIR", hostTemp);
            Assert.StartsWith(hostTemp, Path.GetTempPath().TrimEnd('/'), StringComparison.Ordinal);

            List<ValidationProgress> progress = await DrainAsync(Processor()
                .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)]));

            Assert.False(progress[^1].IsError, progress[^1].Message);
            Assert.Empty(Directory.GetFileSystemEntries(hostTemp, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMPDIR", previous);
            Directory.Delete(hostTemp, recursive: true);
        }
    }

    [Fact]
    public async Task The_temporary_container_is_deleted_after_a_successful_run()
    {
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("A2", SchoolA));
        Guid windowId = Guid.NewGuid();
        await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));

        List<ValidationProgress> progress = await DrainAsync(Processor()
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)]));

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Empty(await WorkspaceContainersAsync());
    }

    [Fact]
    public async Task The_temporary_container_is_deleted_after_a_failed_run()
    {
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB));
        Guid windowId = Guid.NewGuid();
        await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", StrictSchema));

        List<ValidationProgress> progress = await DrainAsync(Processor()
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv, StrictSchema)]));

        Assert.True(progress[^1].IsError);
        Assert.Empty(await WorkspaceContainersAsync());
    }

    [Fact]
    public async Task The_temporary_container_is_deleted_when_a_run_is_cancelled_part_way()
    {
        string csv = Csv(("A1", SchoolA), ("B1", SchoolB), ("C1", SchoolC));
        Guid windowId = Guid.NewGuid();
        BlobContainerClient container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", Schema));
        using CancellationTokenSource cts = new();
        bool sawBucketBlobs = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (ValidationProgress p in Processor()
                               .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv)],
                                   cancellationToken: cts.Token)
                               .WithCancellation(cts.Token))
            {
                if (p.Phase == "Counting")
                {
                    foreach (string name in await WorkspaceContainersAsync())
                    {
                        sawBucketBlobs |= await _blobs.GetBlobContainerClient(name).GetBlobsAsync().AnyAsync();
                    }

                    await cts.CancelAsync();
                }
            }
        });

        Assert.True(sawBucketBlobs);
        Assert.Empty(await WorkspaceContainersAsync());
        Assert.DoesNotContain(await BlobNamesAsync(container), IsDataBlob);
    }

    [Fact]
    public async Task The_error_log_lists_schools_in_the_order_they_first_appear_in_the_file()
    {
        string[] fileOrder = ["8600005", "8600001", "8600009", "8600003", "8600007", "8600002"];
        string csv = Csv(fileOrder.Select(school => ("NotANumber", school)).ToArray());
        Guid windowId = Guid.NewGuid();
        BlobContainerClient container = await SeedAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", StrictSchema));

        List<ValidationProgress> progress = await DrainAsync(new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
                new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new SampleDataGenerators([]))
            .ProcessAsync(windowId, CheckingExerciseType.PupilData, [Dataset("pupils", csv, StrictSchema)]));

        Assert.True(progress[^1].IsError);
        string logName = (await BlobNamesAsync(container)).Single(name => name.Contains("error_log", StringComparison.Ordinal));
        string log = (await container.GetBlobClient(logName).DownloadContentAsync()).Value.Content.ToString();
        string[] logged = log.Split('\n')
            .Where(line => line.StartsWith("--- Validation Failed for School: ", StringComparison.Ordinal))
            .Select(line => line["--- Validation Failed for School: ".Length..].Split(' ')[0])
            .ToArray();
        Assert.Equal(fileOrder, logged);
        Assert.Equal(fileOrder, progress[^1].SchoolSummary!.Select(school => school.Laestab));
    }

    [Fact]
    public async Task Numbers_and_dates_are_written_exactly_as_the_schema_converts_them()
    {
        const string typedSchema = """
        {
          "type": "object",
          "properties": {
            "SCORE":   { "type": ["number", "null"] },
            "COUNT":   { "type": ["integer", "null"] },
            "FLAG":    { "type": ["boolean", "null"] },
            "DOB":     { "type": ["string", "null"], "format": "date" },
            "LAESTAB": { "type": ["string", "null"] }
          }
        }
        """;
        string csv = "SCORE,COUNT,FLAG,DOB,LAESTAB\n-1.10,5,true,03/02/2015," + SchoolA + "\n20.0,,false,," + SchoolA + "\n";

        (List<ValidationProgress> progress, BlobContainerClient container) = await RunAsync(csv, typedSchema);

        Assert.False(progress[^1].IsError, progress[^1].Message);
        string json = (await container.GetBlobClient($"data/{SchoolA}_pupils.json").DownloadContentAsync()).Value.Content.ToString();
        string expected = new JArray(
            new JObject { ["SCORE"] = -1.10m, ["COUNT"] = 5, ["FLAG"] = true, ["DOB"] = "2015-03-02", ["LAESTAB"] = SchoolA },
            new JObject { ["SCORE"] = 20.0m, ["COUNT"] = null, ["FLAG"] = false, ["DOB"] = null, ["LAESTAB"] = SchoolA })
            .ToString(Newtonsoft.Json.Formatting.Indented);
        // The Id is random, so it goes before the text comparison.
        using Newtonsoft.Json.JsonTextReader reader = new(new StringReader(json))
        {
            FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal
        };
        JArray actual = JArray.Load(reader);
        foreach (JObject pupil in actual.Children<JObject>()) pupil.Remove("Id");
        Assert.Equal(expected, actual.ToString(Newtonsoft.Json.Formatting.Indented));
        Assert.Contains("\"SCORE\": -1.10", json);
        Assert.Contains("\"SCORE\": 20.0", json);
    }
}
