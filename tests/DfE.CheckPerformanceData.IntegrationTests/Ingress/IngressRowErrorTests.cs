using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.WindowManagement.SampleData;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

[Collection(nameof(AzuriteCollection))]
public sealed class IngressRowErrorTests(AzuriteFixture fixture)
{
    private const string Secret = "Walktest-Secret";
    private const string SampleLaestab = "9334290";
    private const string EmptyCell = "The cell is empty. Expected a whole number.";

    private readonly BlobServiceClient _blobs = new(fixture.ConnectionString);

    private const string Schema = """
    {
      "type": "object",
      "required": ["URN"],
      "properties": {
        "LAESTAB": { "type": ["string", "null"] },
        "URN":     { "type": "integer" },
        "SURNAME": { "type": ["string", "null"], "maxLength": 10 },
        "QAN":     { "type": "integer", "x-ingress": { "source": "GNUMBER" } }
      }
    }
    """;

    private const string SampleSchemaJson = """
    {
      "type": "object",
      "x-ingress": { "sample": "stub" },
      "required": ["URN"],
      "properties": {
        "LAESTAB": { "type": ["string", "null"] },
        "URN":     { "type": "integer" },
        "SURNAME": { "type": ["string", "null"], "maxLength": 10 },
        "QAN":     { "type": "integer", "x-ingress": { "source": "GNUMBER" } }
      }
    }
    """;

    private const string Header = "LAESTAB,URN,SURNAME,GNUMBER\n";

    private sealed class StubGenerator : ISampleDataGenerator
    {
        public string Name => "stub";

        public IEnumerable<IReadOnlyDictionary<string, string>> Rows(SampleSchool school, SampleSchemaShape schema) =>
        [
            new Dictionary<string, string> { ["URN"] = "", ["SURNAME"] = "Sample", ["GNUMBER"] = "5" }
        ];
    }

    private static string Checksum(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private async Task<(Guid WindowId, BlobContainerClient Container)> SeedAsync(string csv, string schema)
    {
        var windowId = Guid.NewGuid();
        var container = _blobs.GetBlobContainerClient(windowId.ToString());
        await container.CreateIfNotExistsAsync();
        foreach (var (path, content) in new[] { ("ingress/pupils.csv", csv), ("schema/pupils.json", schema) })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            await container.GetBlobClient(path).UploadAsync(stream, overwrite: true);
        }
        return (windowId, container);
    }

    private async Task<(List<ValidationProgress> Progress, BlobContainerClient Container, Guid WindowId)> RunAsync(
        string csv, string schema = Schema, int maxErrorsShown = 100, IReadOnlyList<SampleSchool>? sampleSchools = null)
    {
        var (windowId, container) = await SeedAsync(csv, schema);
        var processor = new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
            new Dictionary<string, BlobServiceClient> { ["app"] = _blobs },
            new SampleDataGenerators([new StubGenerator()]),
            Options.Create(new IngressValidationOptions { MaxErrorsShown = maxErrorsShown }));

        IReadOnlyList<IngressDataset> datasets =
            [new("Pupils", "pupils.csv", Checksum(csv), "pupils.json", Checksum(schema), Included: null)];

        List<ValidationProgress> all = [];
        await foreach (var p in processor.ProcessAsync(windowId, CheckingExerciseType.ResultsEnquiry, datasets,
                           sampleSchools: sampleSchools))
            all.Add(p);
        return (all, container, windowId);
    }

    private static async Task<string> ErrorLogAsync(BlobContainerClient container, Guid windowId)
    {
        var blob = container.GetBlobClient(CheckingExerciseBlobPaths.ErrorLogBlobName(CheckingExerciseType.ResultsEnquiry, windowId));
        return (await blob.DownloadContentAsync()).Value.Content.ToString();
    }

    [Fact]
    public async Task A_failed_run_names_the_school_the_file_the_row_and_the_field()
    {
        var (progress, _, _) = await RunAsync(Header + "8604070,1,Aaa,5\n8604071,1,Bbb,5\n8604071,,Ccc,5\n");

        var last = progress[^1];
        Assert.True(last.IsError);
        Assert.Equal([new IngressRowError("8604071", "Pupils", 4, "URN", EmptyCell)], last.RowErrors);
        Assert.Contains("1 error(s) across 1 school(s)", last.Message);
    }

    [Fact]
    public async Task The_row_is_the_row_of_the_file_after_a_blank_line_and_a_quoted_line_break()
    {
        var csv = Header + "8604070,1,Aaa,5\n\n8604070,2,\"Aa\nBb\",5\n8604070,,Ccc,5\n";

        var (progress, _, _) = await RunAsync(csv);

        Assert.Equal(5, Assert.Single(progress[^1].RowErrors!).Row);
    }

    [Fact]
    public async Task No_error_text_holds_the_value_of_the_cell()
    {
        var (progress, container, windowId) = await RunAsync(Header + $"8604070,98765x,{Secret},5\n");

        var errors = progress[^1].RowErrors!;
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Field == "URN");
        Assert.Contains(errors, e => e.Field == "SURNAME");

        string[] texts =
        [
            .. errors.SelectMany(e => new[] { e.Laestab, e.DataFile, e.Field, e.Problem }),
            .. progress.Select(p => p.Message),
            await ErrorLogAsync(container, windowId)
        ];
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain("98765x", text);
        });
    }

    [Fact]
    public async Task A_field_read_from_another_column_names_the_column_of_the_file()
    {
        var (progress, _, _) = await RunAsync(Header + "8604070,1,Aaa,abc\n");

        Assert.Equal("QAN (from GNUMBER)", Assert.Single(progress[^1].RowErrors!).Field);
    }

    [Fact]
    public async Task A_row_with_no_LAESTAB_says_so()
    {
        var (progress, _, _) = await RunAsync(Header + ",,Aaa,5\n");

        Assert.Equal("No LAESTAB", Assert.Single(progress[^1].RowErrors!).Laestab);
    }

    [Fact]
    public async Task The_page_gets_the_first_errors_only_and_the_log_gets_them_all()
    {
        var csv = Header + "8604070,,Aaa,5\n8604070,,Bbb,5\n8604071,,Ccc,5\n8604071,,Ddd,5\n";

        var (progress, container, windowId) = await RunAsync(csv, maxErrorsShown: 2);

        var last = progress[^1];
        Assert.Equal(2, last.RowErrors!.Count);
        Assert.Equal(4, last.ErrorCount);
        var log = await ErrorLogAsync(container, windowId);
        Assert.Equal(4, log.Split('\n').Count(line => line.Contains("The cell is empty")));
    }

    [Fact]
    public async Task A_clean_run_has_no_row_errors()
    {
        var (progress, _, _) = await RunAsync(Header + "8604070,1,Aaa,5\n");

        Assert.False(progress[^1].IsError);
        Assert.Null(progress[^1].RowErrors);
    }

    [Fact]
    public async Task An_error_in_a_generated_row_has_no_row_number()
    {
        var (progress, container, windowId) = await RunAsync(Header + "8604070,1,Aaa,5\n", SampleSchemaJson,
            sampleSchools: [new SampleSchool(SampleLaestab, "123456")]);

        var error = Assert.Single(progress[^1].RowErrors!);
        Assert.Equal(SampleLaestab, error.Laestab);
        Assert.Null(error.Row);
        Assert.Contains("Generated sample data row", await ErrorLogAsync(container, windowId));
    }

    [Fact]
    public async Task One_school_that_fails_in_two_data_files_counts_once()
    {
        var windowId = Guid.NewGuid();
        var container = _blobs.GetBlobContainerClient(windowId.ToString());
        await container.CreateIfNotExistsAsync();
        var csv = Header + "8604070,,Aaa,5\n";
        foreach (var (path, content) in new[]
                 { ("ingress/pupils.csv", csv), ("ingress/results.csv", csv), ("schema/schema.json", Schema) })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
            await container.GetBlobClient(path).UploadAsync(stream, overwrite: true);
        }

        var processor = new CsvSchemaFileProcessor(NullLogger<CsvSchemaFileProcessor>.Instance,
            new Dictionary<string, BlobServiceClient> { ["app"] = _blobs },
            new SampleDataGenerators([]),
            Options.Create(new IngressValidationOptions()));
        IReadOnlyList<IngressDataset> datasets =
        [
            new("Pupils", "pupils.csv", Checksum(csv), "schema.json", Checksum(Schema), Included: null),
            new("Results", "results.csv", Checksum(csv), "schema.json", Checksum(Schema), Included: null)
        ];

        List<ValidationProgress> progress = [];
        await foreach (var p in processor.ProcessAsync(windowId, CheckingExerciseType.ResultsEnquiry, datasets))
            progress.Add(p);

        var last = progress[^1];
        Assert.Contains("2 error(s) across 1 school(s)", last.Message);
        Assert.Equal(["Pupils", "Results"], last.RowErrors!.Select(e => e.DataFile));
    }
}
