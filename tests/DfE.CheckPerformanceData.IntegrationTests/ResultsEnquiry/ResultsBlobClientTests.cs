using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.ResultsEnquiry;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Infrastructure.BlobStorage;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.ResultsEnquiry;

// AB#296648: the results blob client against real blob storage — the blob path (exercise-scoped
// per docs/adrs/0005-checking-exercises-inside-a-window.md), the per-student filter, the source-tag probe that drives late
// results availability, and the caching that keeps a journey from re-downloading the file on
// every page.
[Collection(nameof(AzuriteCollection))]
public sealed class ResultsBlobClientTests(AzuriteFixture azurite)
{
    private const string Laestab = "8604070";

    private const string ResultsJson = """
    [
      { "CYPMD_ID": "1606464434", "QAN": "6037116X", "QUAL_NAME": "GCSE (9-1) Bus. Studs:Single",
        "SYLLABUS": "1BS0", "SESSION": "S2024", "GRADE": "5", "SOURCE": "16to19_MAIN" },
      { "CYPMD_ID": "1606464434", "QAN": "60181576", "QUAL_NAME": "GCSE (9-1) French",
        "SYLLABUS": "1FR0", "SESSION": "S2024", "GRADE": "7", "SOURCE": "16to19_LR1" },
      { "CYPMD_ID": "9999999999", "QAN": "60180882", "QUAL_NAME": "GCSE (9-1) Art&Des : Fine Art",
        "SYLLABUS": "1AD0", "SESSION": "S2024", "GRADE": "9", "SOURCE": "16to19_MAIN" }
    ]
    """;

    private static ResultsBlobClient NewClient(BlobServiceClient service)
        => new(service, new MemoryCache(new MemoryCacheOptions()));

    private async Task<(Guid WindowId, BlobServiceClient Service)> SeededWindowAsync(string json = ResultsJson)
    {
        var windowId = Guid.NewGuid();
        var service = new BlobServiceClient(azurite.ConnectionString);
        var container = service.GetBlobContainerClient(windowId.ToString());
        await container.CreateAsync();
        await container.UploadBlobAsync(
            ResultsEnquiryBlobPaths.ResultsBlobName(Laestab), BinaryData.FromString(json));
        return (windowId, service);
    }

    [Fact]
    public async Task GetResultsAsync_returns_only_the_requested_students_results()
    {
        var (windowId, service) = await SeededWindowAsync();

        var results = await NewClient(service).GetResultsAsync(windowId, Laestab, "1606464434");

        Assert.Equal(2, results.Count);
        Assert.Equal(["6037116X", "60181576"], results.Select(r => r.Qan).ToArray());
        Assert.All(results, r => Assert.Equal("1606464434", r.CypmdId));
    }

    [Fact]
    public async Task GetResultsAsync_reads_the_exercise_scoped_blob_path()
    {
        // Pinning the path proves the reader and the (future) per-exercise ingress agree.
        var (windowId, service) = await SeededWindowAsync();
        var blob = service.GetBlobContainerClient(windowId.ToString())
            .GetBlobClient("results-enquiry/data/8604070_results.json");

        Assert.True(await blob.ExistsAsync());
        Assert.NotEmpty(await NewClient(service).GetResultsAsync(windowId, Laestab, "1606464434"));
    }

    [Fact]
    public async Task GetResultsAsync_normalises_a_laestab_that_is_not_digits_only()
    {
        var (windowId, service) = await SeededWindowAsync();

        var results = await NewClient(service).GetResultsAsync(windowId, "860/4070", "1606464434");

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task GetResultsAsync_unknown_student_returns_empty()
    {
        var (windowId, service) = await SeededWindowAsync();

        Assert.Empty(await NewClient(service).GetResultsAsync(windowId, Laestab, "0000000000"));
    }

    [Fact]
    public async Task GetResultsAsync_missing_container_returns_empty()
    {
        var service = new BlobServiceClient(azurite.ConnectionString);

        Assert.Empty(await NewClient(service).GetResultsAsync(Guid.NewGuid(), Laestab, "1606464434"));
    }

    [Fact]
    public async Task GetResultsAsync_missing_blob_returns_empty()
    {
        var windowId = Guid.NewGuid();
        var service = new BlobServiceClient(azurite.ConnectionString);
        await service.GetBlobContainerClient(windowId.ToString()).CreateAsync();

        Assert.Empty(await NewClient(service).GetResultsAsync(windowId, Laestab, "1606464434"));
    }

    [Fact]
    public async Task GetResultsAsync_malformed_json_throws_so_a_corrupt_file_surfaces()
    {
        var (windowId, service) = await SeededWindowAsync("{not json");

        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(
            () => NewClient(service).GetResultsAsync(windowId, Laestab, "1606464434"));
    }

    [Fact]
    public async Task GetAllResultsAsync_returns_every_row_across_students_and_source_files()
    {
        // The Results tab lists the whole school's results from every file the release read.
        var (windowId, service) = await SeededWindowAsync();

        var results = await NewClient(service).GetAllResultsAsync(windowId, Laestab);

        Assert.Equal(["6037116X", "60181576", "60180882"], results.Select(r => r.Qan).ToArray());
    }

    [Fact]
    public async Task GetAllResultsAsync_returns_empty_when_the_blob_is_missing()
    {
        var service = new BlobServiceClient(azurite.ConnectionString);

        Assert.Empty(await NewClient(service).GetAllResultsAsync(Guid.NewGuid(), Laestab));
    }

    [Fact]
    public async Task The_school_file_is_downloaded_once_and_then_served_from_cache()
    {
        // A journey reads the results file on the search page, the details page and the summary.
        // Overwriting the blob and still seeing the old value proves the second read never went
        // to storage — the same stale-read assertion the pupil cache tests make.
        var (windowId, service) = await SeededWindowAsync();
        var client = NewClient(service);

        Assert.Equal(2, (await client.GetResultsAsync(windowId, Laestab, "1606464434")).Count);

        await service.GetBlobContainerClient(windowId.ToString())
            .GetBlobClient(ResultsEnquiryBlobPaths.ResultsBlobName(Laestab))
            .UploadAsync(BinaryData.FromString("[]"), overwrite: true);

        Assert.Equal(2, (await client.GetResultsAsync(windowId, Laestab, "1606464434")).Count);
        // A different client instance has its own cache, so it sees the truth.
        Assert.Empty(await NewClient(service).GetResultsAsync(windowId, Laestab, "1606464434"));
    }

    [Fact]
    public async Task GetAllResultsAsync_shares_the_cached_file_with_GetResultsAsync()
    {
        var (windowId, service) = await SeededWindowAsync();
        var client = NewClient(service);

        await client.GetResultsAsync(windowId, Laestab, "1606464434");
        await service.GetBlobContainerClient(windowId.ToString())
            .GetBlobClient(ResultsEnquiryBlobPaths.ResultsBlobName(Laestab))
            .UploadAsync(BinaryData.FromString("[]"), overwrite: true);

        Assert.Equal(3, (await client.GetAllResultsAsync(windowId, Laestab)).Count);
    }

    [Fact]
    public async Task UploadResultsAsync_writes_a_readable_file_and_invalidates_the_cache()
    {
        var windowId = Guid.NewGuid();
        var service = new BlobServiceClient(azurite.ConnectionString);
        var client = NewClient(service);

        // Prime the cache with the empty state, as dev seeding would after a health-check read.
        Assert.Empty(await client.GetResultsAsync(windowId, Laestab, "1606464434"));

        await client.UploadResultsAsync(windowId, Laestab, [new ResultRecord
        {
            CypmdId = "1606464434",
            Qan = "6037116X",
            QualificationName = "GCSE (9-1) Bus. Studs:Single",
            SyllabusCode = "1BS0",
            Session = "S2024",
            Grade = "5",
            SourceFile = ResultsFileTags.Post16Main
        }]);

        var results = await client.GetResultsAsync(windowId, Laestab, "1606464434");

        var only = Assert.Single(results);
        Assert.Equal("6037116X", only.Qan);
        Assert.Equal("5", only.Grade);
        Assert.Equal(ResultsFileTags.Post16Main, only.SourceFile);
    }

    [Theory]
    [InlineData("8604070")]
    [InlineData("860/4070")]
    [InlineData("8604070 ")]
    public async Task An_exercise_storage_read_names_the_blob_the_ingress_run_wrote(string laestab)
    {
        // Ingress writes DataBlobName(exercise id, ..., the supplier's LAESTAB value), which strips
        // only the '/'. The reader must name the same blob, or a value holding any other character
        // makes the school's results vanish.
        var windowId = Guid.NewGuid();
        var exercise = new CheckingExerciseDto
        {
            Id = Guid.NewGuid(), ExerciseType = CheckingExerciseType.ResultsEnquiry,
            UsesExerciseStorage = true, StartDate = DateTime.Today, EndDate = DateTime.Today
        };
        var resolver = Substitute.For<ICheckingExerciseStorageResolver>();
        resolver.ResolveAsync(windowId, CheckingExerciseType.ResultsEnquiry, Arg.Any<CancellationToken>())
            .Returns(exercise);
        var service = new BlobServiceClient(azurite.ConnectionString);
        var container = service.GetBlobContainerClient(windowId.ToString());
        await container.CreateAsync();
        await container.UploadBlobAsync(
            CheckingExerciseBlobPaths.DataBlobName(exercise.Id, CheckingDataType.Results, laestab),
            BinaryData.FromString(ResultsJson));

        var client = new ResultsBlobClient(service, new MemoryCache(new MemoryCacheOptions()), resolver);

        Assert.Equal(3, (await client.GetAllResultsAsync(windowId, laestab)).Count);
    }

    // ── Students with results (AB#296648 follow-up) ──────────────────────────

    [Fact]
    public async Task GetCypmdIdsWithResultsAsync_returns_each_student_once()
    {
        // The pupil search restricts itself to this set, so a student holding two results must not
        // make the set report them twice.
        var (windowId, service) = await SeededWindowAsync();

        var ids = await NewClient(service).GetCypmdIdsWithResultsAsync(windowId, Laestab);

        Assert.Equal(2, ids.Count);
        Assert.Contains("1606464434", ids);
        Assert.Contains("9999999999", ids);
    }

    [Fact]
    public async Task GetCypmdIdsWithResultsAsync_matches_a_student_id_regardless_of_case()
    {
        // GetResultsAsync compares ids case-insensitively, and a set the search filters on must
        // agree with it or a student would be listed and then found to hold nothing.
        var (windowId, service) = await SeededWindowAsync("""
        [{ "CYPMD_ID": "a1b2", "QAN": "60180882", "SESSION": "S2024", "GRADE": "9", "SOURCE": "16to19_MAIN" }]
        """);

        var ids = await NewClient(service).GetCypmdIdsWithResultsAsync(windowId, Laestab);

        Assert.Contains("A1B2", ids);
    }

    [Fact]
    public async Task GetCypmdIdsWithResultsAsync_missing_blob_returns_empty()
    {
        var service = new BlobServiceClient(azurite.ConnectionString);

        Assert.Empty(await NewClient(service).GetCypmdIdsWithResultsAsync(Guid.NewGuid(), Laestab));
    }

    [Fact]
    public async Task GetCypmdIdsWithResultsAsync_shares_the_cached_file()
    {
        // One autocomplete keystroke must not cost a blob download.
        var (windowId, service) = await SeededWindowAsync();
        var client = NewClient(service);

        await client.GetResultsAsync(windowId, Laestab, "1606464434");
        await service.GetBlobContainerClient(windowId.ToString())
            .GetBlobClient(ResultsEnquiryBlobPaths.ResultsBlobName(Laestab))
            .UploadAsync(BinaryData.FromString("[]"), overwrite: true);

        Assert.Equal(2, (await client.GetCypmdIdsWithResultsAsync(windowId, Laestab)).Count);
    }
}
