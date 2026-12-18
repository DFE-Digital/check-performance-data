using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

// The 16-19 supplier delivers TWO pupil CSVs per window (included + non-included) and the
// non-included file has no P_INCL column, so inclusion is stamped from the file of origin.
// Both must land in ONE data/{laestab}_pupils.json per school within a SINGLE run, because
// a second run would overwrite the first's output.
[Collection(nameof(AzuriteCollection))]
public sealed class CsvSchemaFileProcessorTests(AzuriteFixture fixture)
{
    private readonly BlobServiceClient _blobs = new(fixture.ConnectionString);

    private const string IncludedSchema = """
    {
      "type": "object",
      "properties": {
        "Id":       { "type": ["string", "null"] },
        "INCLUDED": { "type": "boolean" },
        "INCLUDABLE": { "type": "boolean" },
        "CYPMD_ID": { "type": ["string", "null"] },
        "SURNAME":  { "type": ["string", "null"] },
        "FORENAMES":{ "type": ["string", "null"] },
        "LAESTAB":  { "type": ["string", "null"] },
        "ULN":      { "type": ["string", "null"] },
        "P_INCL":   { "type": ["integer", "null"] }
      }
    }
    """;

    private const string NonIncludedSchema = """
    {
      "type": "object",
      "properties": {
        "Id":       { "type": ["string", "null"] },
        "INCLUDED": { "type": "boolean" },
        "INCLUDABLE": { "type": "boolean" },
        "CYPMD_ID": { "type": ["string", "null"] },
        "SURNAME":  { "type": ["string", "null"] },
        "FORENAMES":{ "type": ["string", "null"] },
        "LAESTAB":  { "type": ["string", "null"] },
        "ULN":      { "type": ["string", "null"] },
        "CampID_0": { "type": ["string", "null"] }
      }
    }
    """;

    private const string IncludedCsv =
        "CYPMD_ID,SURNAME,FORENAMES,LAESTAB,ULN,P_INCL\n500001,Smith,Alice,8604070,9900000001,501\n";

    private const string NonIncludedCsv =
        "CYPMD_ID,SURNAME,FORENAMES,LAESTAB,ULN,CampID_0\n500002,Jones,Bob,8604070,9900000002,C0\n";

    private static string Checksum(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private async Task<BlobContainerClient> SeedWindowAsync(Guid windowId, params (string Path, string Content)[] files)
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

    private CsvSchemaFileProcessor Processor() => new(
        NullLogger<CsvSchemaFileProcessor>.Instance,
        new Dictionary<string, BlobServiceClient> { ["app"] = _blobs }, new DfE.CheckPerformanceData.Infrastructure.Ingress.SampleData.SampleDataGenerators([]), Options.Create(new IngressValidationOptions()));

    private static async Task<List<ValidationProgress>> DrainAsync(IAsyncEnumerable<ValidationProgress> stream)
    {
        List<ValidationProgress> all = [];
        await foreach (var p in stream) all.Add(p);
        return all;
    }

    private static async Task<JArray?> ReadPupilsAsync(BlobContainerClient container, string laestab)
    {
        var blob = container.GetBlobClient($"data/{laestab}_pupils.json");
        if (!await blob.ExistsAsync()) return null;
        var content = await blob.DownloadContentAsync();
        return JArray.Parse(content.Value.Content.ToString());
    }

    [Fact]
    public async Task Merges_two_datasets_into_one_blob_per_school_marking_each_population()
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/included.csv", IncludedCsv),
            ("ingress/nonincluded.csv", NonIncludedCsv),
            ("schema/included.json", IncludedSchema),
            ("schema/nonincluded.json", NonIncludedSchema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("included", "included.csv", Checksum(IncludedCsv), "included.json", Checksum(IncludedSchema), Included: true),
            new("nonincluded", "nonincluded.csv", Checksum(NonIncludedCsv), "nonincluded.json", Checksum(NonIncludedSchema), Included: false)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));

        var last = progress[^1];
        Assert.False(last.IsError);
        Assert.Equal(2, last.RecordsRead);

        var pupils = await ReadPupilsAsync(container, "8604070");
        Assert.NotNull(pupils);
        Assert.Equal(2, pupils!.Count);

        var alice = pupils.Children<JObject>().Single(p => p["SURNAME"]!.Value<string>() == "Smith");
        var bob = pupils.Children<JObject>().Single(p => p["SURNAME"]!.Value<string>() == "Jones");

        Assert.True(alice["INCLUDED"]!.Value<bool>());
        Assert.False(bob["INCLUDED"]!.Value<bool>());
        Assert.Equal(501, alice["P_INCL"]!.Value<int>());
        Assert.Null(bob["P_INCL"]);          // not in the non-included schema
        Assert.Equal("C0", bob["CampID_0"]!.Value<string>());
        Assert.NotEqual(Guid.Empty, Guid.Parse(alice["Id"]!.Value<string>()!));
    }

    [Fact]
    public async Task A_pupils_id_is_always_generated_on_ingress_even_when_the_schema_and_file_disagree()
    {
        // A pupil's Id is ours, never the supplier's. The supplier's schema does not declare one,
        // and a file that does carry one must not set it.
        const string schema = """
        {
          "type": "object",
          "properties": {
            "CYPMD_ID": { "type": ["string", "null"] },
            "SURNAME":  { "type": ["string", "null"] },
            "LAESTAB":  { "type": ["string", "null"] }
          }
        }
        """;
        const string supplied = "11111111-1111-1111-1111-111111111111";
        var csv = $"Id,CYPMD_ID,SURNAME,LAESTAB\n{supplied},500001,Smith,8604070\n{supplied},500002,Jones,8604070\n";
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId, ("ingress/pupils.csv", csv), ("schema/pupils.json", schema));

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData,
            [new IngressDataset("pupils", "pupils.csv", Checksum(csv), "pupils.json", Checksum(schema), Included: null)]));

        Assert.False(progress[^1].IsError);
        var ids = (await ReadPupilsAsync(container, "8604070"))!.Children<JObject>()
            .Select(p => Guid.Parse(p["Id"]!.Value<string>()!)).ToList();
        Assert.Equal(2, ids.Count);
        Assert.DoesNotContain(Guid.Empty, ids);
        Assert.DoesNotContain(Guid.Parse(supplied), ids);
        Assert.Equal(2, ids.Distinct().Count());
    }

    [Fact]
    public async Task An_error_in_either_dataset_writes_nothing()
    {
        var windowId = Guid.NewGuid();
        // CampID_0 is declared integer-only here, so the string value in the CSV fails validation.
        const string strictSchema = """
        {
          "type": "object",
          "properties": {
            "Id":       { "type": ["string", "null"] },
            "INCLUDED": { "type": "boolean" },
            "INCLUDABLE": { "type": "boolean" },
            "SURNAME":  { "type": ["string", "null"] },
            "FORENAMES":{ "type": ["string", "null"] },
            "CYPMD_ID": { "type": ["string", "null"] },
            "LAESTAB":  { "type": ["string", "null"] },
            "CampID_0": { "type": "integer" }
          }
        }
        """;

        var container = await SeedWindowAsync(windowId,
            ("ingress/included.csv", IncludedCsv),
            ("ingress/nonincluded.csv", NonIncludedCsv),
            ("schema/included.json", IncludedSchema),
            ("schema/strict.json", strictSchema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("included", "included.csv", Checksum(IncludedCsv), "included.json", Checksum(IncludedSchema), Included: true),
            new("nonincluded", "nonincluded.csv", Checksum(NonIncludedCsv), "strict.json", Checksum(strictSchema), Included: false)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));

        var last = progress[^1];
        Assert.True(last.IsError);
        Assert.Null(await ReadPupilsAsync(container, "8604070"));
    }

    // A KS4 schema declares no INCLUDED property at all — inclusion comes from the record's own
    // P_INCL. This is the shape every pre-16-19 window uses.
    private const string Ks4Schema = """
    {
      "type": "object",
      "properties": {
        "Id":       { "type": ["string", "null"] },
        "CYPMD_ID": { "type": ["string", "null"] },
        "SURNAME":  { "type": ["string", "null"] },
        "FORENAMES":{ "type": ["string", "null"] },
        "LAESTAB":  { "type": ["string", "null"] },
        "ULN":      { "type": ["string", "null"] },
        "P_INCL":   { "type": ["integer", "null"] }
      }
    }
    """;

    [Fact]
    public async Task A_single_ks4_dataset_run_is_unchanged_and_stamps_nothing()
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/pupils.csv", IncludedCsv),
            ("schema/ks4.json", Ks4Schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "pupils.csv", Checksum(IncludedCsv), "ks4.json", Checksum(Ks4Schema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));

        Assert.False(progress[^1].IsError);

        var pupils = await ReadPupilsAsync(container, "8604070");
        var alice = Assert.Single(pupils!.Children<JObject>());
        // The stamp is guarded by schema.Properties.ContainsKey("INCLUDED"), so a KS4 file never
        // gains the marker and its inclusion stays driven by P_INCL alone.
        Assert.Null(alice["INCLUDED"]);
        Assert.Equal(501, alice["P_INCL"]!.Value<int>());
    }

    // A pupil file that carries each pupil's own inclusion code (KS4 P_INCL, KS2 PINCL_Flag) names
    // its rule in the schema: which field, which codes are included, and the words schools see for
    // each code. Ingress stamps INCLUDED and the description from it, so no reader knows a code.
    private const string SchemaWithInclusionRule = """
    {
      "type": "object",
      "additionalProperties": false,
      "x-ingress": {
        "inclusion": {
          "field": "P_INCL",
          "included": ["401"],
          "descriptionField": "P_INCL_DESC",
          "descriptions": { "401": "Included words", "402": "Not included words" }
        }
      },
      "properties": {
        "INCLUDED":    { "type": "boolean" },
        "INCLUDABLE":  { "type": "boolean" },
        "SURNAME":     { "type": ["string", "null"] },
        "LAESTAB":     { "type": ["string", "null"] },
        "P_INCL":      { "type": ["string", "null"] },
        "P_INCL_DESC": { "type": ["string", "null"] }
      }
    }
    """;

    private async Task<(ValidationProgress Last, JObject? Pupil)> RunInclusionRuleAsync(
        string csv, string schema, bool? slotIncluded = null)
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/pupils.csv", csv),
            ("schema/pupils.json", schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "pupils.csv", Checksum(csv), "pupils.json", Checksum(schema), Included: slotIncluded)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));
        var pupils = await ReadPupilsAsync(container, "8604070");
        return (progress[^1], pupils?.Children<JObject>().Single());
    }

    [Theory]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,401\n", true, "Included words")]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,402\n", false, "Not included words")]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070, 401 \n", true, "Included words")]
    [InlineData("SURNAME,LAESTAB,P_INCL,P_INCL_DESC\nSmith,8604070,401,From the supplier\n", true, "From the supplier")]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,999\n", false, null)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,\n", false, null)]
    public async Task The_schemas_inclusion_rule_stamps_INCLUDED_and_the_description(
        string csv, bool included, string? description)
    {
        var (last, pupil) = await RunInclusionRuleAsync(csv, SchemaWithInclusionRule);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(included, pupil!["INCLUDED"]!.Value<bool>());
        Assert.Equal(description ?? string.Empty, pupil["P_INCL_DESC"]?.Value<string>() ?? string.Empty);
    }

    // 16-19 (#841): the file a student came from decides inclusion, so the schema's rule gives
    // the words for a code and names no included codes.
    private const string SchemaWithDescriptionsOnly = """
    {
      "type": "object",
      "additionalProperties": false,
      "x-ingress": {
        "inclusion": {
          "field": "P_INCL",
          "descriptionField": "P_INCL_DESC",
          "descriptions": { "501": "Included words", "502": "Not included words" }
        }
      },
      "properties": {
        "INCLUDED":    { "type": "boolean" },
        "INCLUDABLE":  { "type": "boolean" },
        "SURNAME":     { "type": ["string", "null"] },
        "LAESTAB":     { "type": ["string", "null"] },
        "P_INCL":      { "type": ["integer", "null"] },
        "P_INCL_DESC": { "type": ["string", "null"] }
      }
    }
    """;

    [Theory]
    [InlineData("501", "Included words")]
    [InlineData("502", "Not included words")]
    [InlineData("505", null)]
    public async Task A_rule_with_descriptions_only_describes_the_code_and_the_slot_decides_inclusion(
        string code, string? description)
    {
        var (last, pupil) = await RunInclusionRuleAsync(
            $"SURNAME,LAESTAB,P_INCL\nSmith,8604070,{code}\n", SchemaWithDescriptionsOnly, slotIncluded: true);

        Assert.False(last.IsError, last.Message);
        Assert.True(pupil!["INCLUDED"]!.Value<bool>());
        Assert.Equal(description ?? string.Empty, pupil["P_INCL_DESC"]?.Value<string>() ?? string.Empty);
    }

    [Fact]
    public async Task A_rule_with_descriptions_only_on_a_slot_that_does_not_say_if_its_file_is_included_fails_the_run_by_name()
    {
        // Nothing would stamp INCLUDED, so every row would fail validation with a type error.
        var (last, _) = await RunInclusionRuleAsync(
            "SURNAME,LAESTAB,P_INCL\nSmith,8604070,501\n", SchemaWithDescriptionsOnly, slotIncluded: null);

        Assert.True(last.IsError);
        Assert.Contains("x-ingress.inclusion", last.Message);
    }

    [Fact]
    public async Task A_rule_with_no_included_codes_and_no_description_field_fails_the_run_by_name()
    {
        const string schema = """
        {
          "type": "object",
          "x-ingress": { "inclusion": { "field": "P_INCL" } },
          "properties": {
            "INCLUDED":   { "type": "boolean" },
            "INCLUDABLE": { "type": "boolean" },
            "SURNAME":    { "type": ["string", "null"] },
            "LAESTAB":    { "type": ["string", "null"] },
            "P_INCL":     { "type": ["integer", "null"] }
          }
        }
        """;

        var (last, _) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,501\n", schema, slotIncluded: true);

        Assert.True(last.IsError);
        Assert.Contains("x-ingress.inclusion", last.Message);
    }

    [Fact]
    public async Task An_inclusion_rule_that_describes_a_code_more_than_once_fails_the_run_by_name()
    {
        var schema = SchemaWithInclusionRule.Replace("\"402\": \"Not included words\"", "\" 401 \": \"Other words\"");

        var (last, _) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,401\n", schema);

        Assert.True(last.IsError);
        Assert.Contains("x-ingress.inclusion", last.Message);
    }

    [Theory]
    [InlineData("\"=1+1\"")]
    [InlineData("\"\"")]
    [InlineData("7")]
    public async Task An_inclusion_rule_with_words_that_ingress_refuses_fails_the_run_by_name(string words)
    {
        var schema = SchemaWithInclusionRule.Replace("\"Not included words\"", words);

        var (last, _) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,401\n", schema);

        Assert.True(last.IsError);
        Assert.Contains("x-ingress.inclusion", last.Message);
        Assert.Contains("402", last.Message);
    }

    [Fact]
    public async Task The_slots_file_of_origin_stamp_wins_over_the_schemas_rule()
    {
        var (last, pupil) = await RunInclusionRuleAsync(
            "SURNAME,LAESTAB,P_INCL\nSmith,8604070,402\n", SchemaWithInclusionRule, slotIncluded: true);

        Assert.False(last.IsError, last.Message);
        Assert.True(pupil!["INCLUDED"]!.Value<bool>());
    }

    [Fact]
    public async Task A_rule_on_a_schema_that_does_not_declare_INCLUDED_fails_the_run_by_name()
    {
        var schema = SchemaWithInclusionRule.Replace("\"INCLUDED\":    { \"type\": \"boolean\" },", string.Empty);

        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,401\n", schema);

        Assert.True(last.IsError);
        Assert.Contains("INCLUDED", last.Message);
        Assert.Null(pupil);
    }

    // The shipped schemas carry the real codes. Each supplier file must land with the inclusion the
    // spec gives it: KS4 401/403/414/421/431 included (KS4 Autumn also names 412 and 425 not
    // included); KS2 201 included, 202 and 203 not.
    [Theory]
    [InlineData("ks4june", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,401,8604070,100001\n", true)]
    [InlineData("ks4june", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,431,8604070,100001\n", true)]
    [InlineData("ks4june", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,402,8604070,100001\n", false)]
    [InlineData("ks4autumn", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,401,8604070,100001\n", true)]
    [InlineData("ks4autumn", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,431,8604070,100001\n", true)]
    [InlineData("ks4autumn", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,412,8604070,100001\n", false)]
    [InlineData("ks2", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,7,Smith,Al,201,8604070,100001\n", true)]
    [InlineData("ks2", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,7,Smith,Al,202,8604070,100001\n", false)]
    [InlineData("ks2", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,7,Smith,Al,203,8604070,100001\n", false)]
    public async Task A_shipped_pupil_schema_stamps_inclusion_from_its_own_codes(string folder, string csv, bool included)
    {
        var schema = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Data", "Ingress", folder, "pupils_schema.json"));

        var (last, pupil) = await RunInclusionRuleAsync(csv, schema);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(included, pupil!["INCLUDED"]!.Value<bool>());
        Assert.False(string.IsNullOrEmpty(pupil["P_INCL_DESC"]?.Value<string>()));
    }

    [Theory]
    [InlineData("ks2", "pupils_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,912345678,Smith,Al,201,8604070,100001\n", "912345678")]
    [InlineData("ks2", "pupils-december_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,012345678,Smith,Al,202,8604070,100001\n", "012345678")]
    [InlineData("ks4june", "pupils_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,012345678,Smith,Al,401,8604070,100001\n", "012345678")]
    [InlineData("ks4autumn", "pupils_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,912345678,Smith,Al,401,8604070,100001\n", "912345678")]
    public async Task A_shipped_pupil_schema_keeps_matchref_as_a_string(
        string folder, string file, string csv, string expected)
    {
        var schema = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Data", "Ingress", folder, file));

        var (last, pupil) = await RunInclusionRuleAsync(csv, schema);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(JTokenType.String, pupil!["MATCHREF"]!.Type);
        Assert.Equal(expected, pupil["MATCHREF"]!.Value<string>());
    }

    [Fact]
    public async Task A_dataset_with_no_marker_does_not_claim_inclusion_when_the_schema_declares_it()
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/included.csv", IncludedCsv),
            ("schema/included.json", IncludedSchema));

        // Misconfiguration guard: the schema declares INCLUDED but the dataset supplies no
        // marker, so nothing is stamped and the boolean field cannot be satisfied. The run must
        // fail loudly rather than silently writing pupils with an unset inclusion.
        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "included.csv", Checksum(IncludedCsv), "included.json", Checksum(IncludedSchema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));

        Assert.True(progress[^1].IsError);
        Assert.Null(await ReadPupilsAsync(container, "8604070"));
    }

    // #711: who may be asked to be included. A schema names the codes in x-ingress.includable
    // (16-19 P_INCL 502, a student in the included file who is not in the measures). The rule
    // decides alone (#750); a record that is not included is includable only without a rule.
    // Readers read INCLUDABLE, never a code.
    private const string SchemaWithIncludableRule = """
    {
      "type": "object",
      "additionalProperties": false,
      "x-ingress": {
        "includable": { "field": "P_INCL", "codes": ["502"] }
      },
      "properties": {
        "INCLUDED":   { "type": "boolean" },
        "INCLUDABLE": { "type": "boolean" },
        "SURNAME":    { "type": ["string", "null"] },
        "LAESTAB":    { "type": ["string", "null"] },
        "P_INCL":     { "type": ["string", "null"] }
      }
    }
    """;

    [Theory]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", true, true)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070, 502 \n", true, true)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,501\n", true, false)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,\n", true, false)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,501\n", false, false)]
    [InlineData("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", false, true)]
    public async Task The_schemas_includable_rule_alone_stamps_INCLUDABLE(
        string csv, bool slotIncluded, bool includable)
    {
        var (last, pupil) = await RunInclusionRuleAsync(csv, SchemaWithIncludableRule, slotIncluded);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(slotIncluded, pupil!["INCLUDED"]!.Value<bool>());
        Assert.Equal(includable, pupil["INCLUDABLE"]!.Value<bool>());
    }

    [Fact]
    public async Task A_schema_with_no_includable_rule_stamps_INCLUDABLE_as_not_included()
    {
        var (included, includedPupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,401\n", SchemaWithInclusionRule);
        var (notIncluded, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,402\n", SchemaWithInclusionRule);

        Assert.False(included.IsError, included.Message);
        Assert.False(notIncluded.IsError, notIncluded.Message);
        Assert.False(includedPupil!["INCLUDABLE"]!.Value<bool>());
        Assert.True(pupil!["INCLUDABLE"]!.Value<bool>());
    }

    // Without INCLUDABLE a pupil file would offer nobody for inclusion, and nothing would say so.
    // An uploaded schema can do this as easily as a shipped one, so the run fails by name.
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task A_schema_declaring_INCLUDED_but_not_INCLUDABLE_fails_the_run_by_name(bool? slotIncluded)
    {
        var schema = SchemaWithInclusionRule.Replace("\"INCLUDABLE\":  { \"type\": \"boolean\" },", string.Empty);

        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,402\n", schema, slotIncluded);

        Assert.True(last.IsError);
        Assert.Contains("declares INCLUDED but not INCLUDABLE", last.Message);
        Assert.Null(pupil);
    }

    [Fact]
    public async Task An_includable_rule_on_a_schema_that_does_not_declare_INCLUDABLE_fails_the_run_by_name()
    {
        var schema = SchemaWithIncludableRule.Replace("\"INCLUDABLE\": { \"type\": \"boolean\" },", string.Empty);

        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", schema, slotIncluded: true);

        Assert.True(last.IsError);
        Assert.Contains("INCLUDABLE", last.Message);
        Assert.Null(pupil);
    }

    [Fact]
    public async Task An_includable_rule_that_reads_an_undeclared_field_fails_the_run_by_name()
    {
        var schema = SchemaWithIncludableRule.Replace("\"field\": \"P_INCL\"", "\"field\": \"P_NOPE\"");

        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", schema, slotIncluded: true);

        Assert.True(last.IsError);
        Assert.Contains("P_NOPE", last.Message);
        Assert.Null(pupil);
    }

    // INCLUDABLE is derived from INCLUDED. A slot with no file of origin and a schema with no
    // inclusion rule stamp neither, so both are left null and the rows fail validation: the run
    // fails rather than write a file that offers nobody for inclusion.
    [Fact]
    public async Task A_schema_declaring_INCLUDABLE_with_nothing_to_stamp_INCLUDED_fails_the_run()
    {
        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", SchemaWithIncludableRule);

        Assert.True(last.IsError);
        Assert.Contains("Validation failed", last.Message);
        Assert.Null(pupil);
    }

    // A rule that cannot be honoured fails the run before any row is read, like the inclusion rule.
    [Theory]
    [InlineData("{ \"codes\": [\"502\"] }", "names no field")]
    [InlineData("{ \"field\": \"P_INCL\" }", "names no codes")]
    [InlineData("{ \"field\": \"P_INCL\", \"codes\": [] }", "names no codes")]
    [InlineData("{ \"field\": \"P_INCL\", \"codes\": [\"502\", \" \"] }", "names a blank code")]
    public async Task An_includable_rule_that_cannot_be_honoured_fails_the_run_by_name(string rule, string error)
    {
        var schema = SchemaWithIncludableRule.Replace(
            "\"includable\": { \"field\": \"P_INCL\", \"codes\": [\"502\"] }", $"\"includable\": {rule}");

        var (last, pupil) = await RunInclusionRuleAsync("SURNAME,LAESTAB,P_INCL\nSmith,8604070,502\n", schema, slotIncluded: true);

        Assert.True(last.IsError);
        Assert.Contains(error, last.Message);
        Assert.Null(pupil);
    }

    // The shipped schemas: KS4 June and KS2 stamp INCLUDABLE as "not included"; KS4 Autumn names
    // its includable codes (#750), so a not-included code outside them is not includable; the
    // 16-19 included file names 502; the 16-19 non-included file has no rule and every row is
    // includable.
    [Theory]
    [InlineData("ks4june", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,401,8604070,100001\n", null, false)]
    [InlineData("ks4june", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,402,8604070,100001\n", null, true)]
    [InlineData("ks4autumn", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,401,8604070,100001\n", null, false)]
    [InlineData("ks4autumn", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,425,8604070,100001\n", null, true)]
    [InlineData("ks4autumn", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,427,8604070,100001\n", null, true)]
    [InlineData("ks4autumn", "pupils_schema.json", "UPN,CYPMD_ID,SURNAME,FORENAME,P_INCL,LAESTAB,URN\nA1,1,Smith,Al,405,8604070,100001\n", null, false)]
    [InlineData("ks2", "pupils_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,7,Smith,Al,201,8604070,100001\n", null, false)]
    [InlineData("ks2", "pupils-december_schema.json", "UPN,CYPMD_ID,MATCHREF,SURNAME,FORENAME,PINCL_Flag,LAESTAB,URN\nA1,1,7,Smith,Al,202,8604070,100001\n", null, true)]
    [InlineData("post16", "students-included_schema.json", "CYPMD_ID,SURNAME,FORENAMES,P_INCL,LAESTAB\n1,Smith,Al,501,8604070\n", true, false)]
    [InlineData("post16", "students-included_schema.json", "CYPMD_ID,SURNAME,FORENAMES,P_INCL,LAESTAB\n1,Smith,Al,502,8604070\n", true, true)]
    [InlineData("post16", "students-included_schema.json", "CYPMD_ID,SURNAME,FORENAMES,P_INCL,LAESTAB\n1,Smith,Al,505,8604070\n", true, false)]
    [InlineData("post16", "students-non-included_schema.json", "CYPMD_ID,SURNAME,FORENAMES,LAESTAB\n1,Smith,Al,8604070\n", false, true)]
    public async Task A_shipped_pupil_schema_stamps_INCLUDABLE(string folder, string file, string csv, bool? slotIncluded, bool includable)
    {
        var schema = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Data", "Ingress", folder, file));

        var (last, pupil) = await RunInclusionRuleAsync(csv, schema, slotIncluded);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(includable, pupil!["INCLUDABLE"]!.Value<bool>());
    }

    // #841: the shipped 16-19 included schema gives the words for 501 and 502 and for no other
    // code, and the included slot still decides inclusion.
    [Theory]
    [InlineData("501", true)]
    [InlineData("502", true)]
    [InlineData("505", false)]
    public async Task The_shipped_16_19_included_schema_describes_the_inclusion_code(string code, bool described)
    {
        var schema = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Data", "Ingress", "post16", "students-included_schema.json"));

        var (last, pupil) = await RunInclusionRuleAsync(
            $"CYPMD_ID,SURNAME,FORENAMES,P_INCL,LAESTAB\n1,Smith,Al,{code},8604070\n", schema, slotIncluded: true);

        Assert.False(last.IsError, last.Message);
        Assert.True(pupil!["INCLUDED"]!.Value<bool>());
        Assert.Equal(described, !string.IsNullOrEmpty(pupil["P_INCL_DESC"]?.Value<string>()));
    }

    private const string SchemaWithCodeDescriptions = """
    {
      "type": "object",
      "additionalProperties": false,
      "x-ingress": {
        "codeDescriptions": [
          { "field": "R_INCL", "descriptionField": "R_INCL_WORDS", "descriptions": { "51": "Words for 51" } },
          { "field": "QUAL_KS4", "descriptionField": "QUAL_KS4_WORDS", "descriptions": { "59": "Words for 59" } }
        ]
      },
      "properties": {
        "SURNAME":        { "type": ["string", "null"] },
        "LAESTAB":        { "type": ["string", "null"] },
        "R_INCL":         { "type": ["integer", "null"] },
        "R_INCL_WORDS":   { "type": ["string", "null"] },
        "QUAL_KS4":       { "type": ["integer", "null"] },
        "QUAL_KS4_WORDS": { "type": ["string", "null"] }
      }
    }
    """;

    [Fact]
    public async Task A_schemas_code_descriptions_are_written_for_each_field_at_ingress()
    {
        var (last, record) = await RunInclusionRuleAsync(
            "SURNAME,LAESTAB,R_INCL,QUAL_KS4\nSmith,8604070,51,60\n", SchemaWithCodeDescriptions);

        Assert.False(last.IsError, last.Message);
        Assert.Equal("Words for 51", record!["R_INCL_WORDS"]!.Value<string>());
        Assert.True(string.IsNullOrEmpty(record["QUAL_KS4_WORDS"]?.Value<string>()));
    }

    [Fact]
    public async Task A_code_description_rule_the_schema_cannot_honour_fails_the_run_by_name()
    {
        var schema = SchemaWithCodeDescriptions.Replace(
            "\"descriptionField\": \"R_INCL_WORDS\"", "\"descriptionField\": \"NOT_DECLARED\"");

        var (last, record) = await RunInclusionRuleAsync(
            "SURNAME,LAESTAB,R_INCL,QUAL_KS4\nSmith,8604070,51,60\n", schema);

        Assert.True(last.IsError);
        Assert.Contains("x-ingress.codeDescriptions", last.Message);
        Assert.Null(record);
    }

    private static readonly string[] ResultDescriptions =
        ["R_INCL_DESCRIPTION", "R_INCL_EM_DESCRIPTION", "QUAL_KS4_DESCRIPTION"];

    private async Task<(ValidationProgress Last, List<JObject> Records)> RunRecordsAsync(string csv, string schema)
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/results.csv", csv),
            ("schema/results.json", schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("results", "results.csv", Checksum(csv), "results.json", Checksum(schema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));
        var records = await ReadPupilsAsync(container, "8604070");
        return (progress[^1], records?.Children<JObject>().ToList() ?? []);
    }

    [Theory]
    [InlineData("results-included_schema.json")]
    [InlineData("results-non-included_schema.json")]
    [InlineData("results-included-revised_schema.json")]
    [InlineData("results-non-included-revised_schema.json")]
    [InlineData("results-included-revised-retention_schema.json")]
    public async Task A_shipped_16_19_results_schema_describes_each_code_and_leaves_any_other_code_blank(string file)
    {
        var schema = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Data", "Ingress", "post16", file));
        string[] describedCodes = ["51,57,59", "52,58,60", "53,57,59", "54,58,60", "55,57,59", "56,58,60"];
        string[] otherCodes = ["99,99,99", ",,"];
        var csv = "CYPMD_ID,SURNAME,R_INCL,R_INCL_EM,QUAL_KS4,LAESTAB\n" + string.Concat(
            describedCodes.Concat(otherCodes).Select((codes, row) => $"{row + 1},Smith,{codes},8604070\n"));

        var (last, records) = await RunRecordsAsync(csv, schema);

        Assert.False(last.IsError, last.Message);
        Assert.Equal(describedCodes.Length + otherCodes.Length, records.Count);
        Assert.All(records.Take(describedCodes.Length), record => Assert.All(ResultDescriptions,
            field => Assert.False(string.IsNullOrEmpty(record[field]?.Value<string>()))));
        Assert.All(records.Skip(describedCodes.Length), record => Assert.All(ResultDescriptions,
            field => Assert.True(string.IsNullOrEmpty(record[field]?.Value<string>()))));
        Assert.All(ResultDescriptions.Select((field, column) => (Field: field, Column: column)), description =>
            Assert.Equal(
                describedCodes.Select(codes => codes.Split(',')[description.Column]).Distinct().Count(),
                records.Take(describedCodes.Length)
                    .Select(record => record[description.Field]!.Value<string>()).Distinct().Count()));
    }

    [Fact]
    public async Task A_schema_with_an_institution_key_splits_the_file_by_that_column()
    {
        // The previously published file has no LAESTAB column: its DfE number is LAESTAB_0.
        const string schema = """
        {
          "type": "object",
          "x-ingress": { "institutionKey": "LAESTAB_0" },
          "properties": {
            "CYPMD_ID":  { "type": ["string", "null"] },
            "SURNAME_0": { "type": ["string", "null"] },
            "LAESTAB_0": { "type": ["string", "null"] }
          }
        }
        """;
        const string csv = "CYPMD_ID,SURNAME_0,LAESTAB_0\n500001,Smith,8604070\n500002,Jones,8604071\n";
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/previous.csv", csv),
            ("schema/previous.json", schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "previous.csv", Checksum(csv), "previous.json", Checksum(schema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData, datasets));

        Assert.False(progress[^1].IsError, progress[^1].Message);
        Assert.Equal("Smith", Assert.Single((await ReadPupilsAsync(container, "8604070"))!)["SURNAME_0"]!.ToString());
        Assert.Equal("Jones", Assert.Single((await ReadPupilsAsync(container, "8604071"))!)["SURNAME_0"]!.ToString());
    }

    private static async Task<List<string>> ListBlobNamesAsync(BlobContainerClient container)
    {
        List<string> names = [];
        await foreach (var blob in container.GetBlobsAsync())
        {
            names.Add(blob.Name);
        }
        return names;
    }

    [Fact]
    public async Task ARunForAnExercise_WritesUnderThatExercisesPrefix()
    {
        var windowId = Guid.NewGuid();
        var exerciseId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/pupils.csv", IncludedCsv),
            ("schema/ks4.json", Ks4Schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "pupils.csv", Checksum(IncludedCsv), "ks4.json", Checksum(Ks4Schema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(
            windowId, CheckingExerciseType.PupilData, datasets, checkingExerciseId: exerciseId));

        Assert.False(progress[^1].IsError);

        var writtenBlobNames = await ListBlobNamesAsync(container);

        Assert.Contains(writtenBlobNames, name =>
            name.StartsWith($"exercises/{exerciseId}/data/", StringComparison.Ordinal));
        Assert.DoesNotContain(writtenBlobNames, name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARunWithNoExerciseId_KeepsWritingTheLegacyPaths()
    {
        var windowId = Guid.NewGuid();
        var container = await SeedWindowAsync(windowId,
            ("ingress/pupils.csv", IncludedCsv),
            ("schema/ks4.json", Ks4Schema));

        IReadOnlyList<IngressDataset> datasets =
        [
            new("pupils", "pupils.csv", Checksum(IncludedCsv), "ks4.json", Checksum(Ks4Schema), Included: null)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(
            windowId, CheckingExerciseType.PupilData, datasets, checkingExerciseId: null));

        Assert.False(progress[^1].IsError);

        var writtenBlobNames = await ListBlobNamesAsync(container);

        Assert.Contains(writtenBlobNames, name => name.StartsWith("data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedRun_LeavesThePreviousOutputInPlace()
    {
        // Clearing before validation destroyed a school's good data whenever the new file was bad.
        var windowId = Guid.NewGuid();
        const string strictSchema = """
        {
          "type": "object",
          "properties": {
            "Id":       { "type": ["string", "null"] },
            "INCLUDED": { "type": "boolean" },
            "INCLUDABLE": { "type": "boolean" },
            "SURNAME":  { "type": ["string", "null"] },
            "FORENAMES":{ "type": ["string", "null"] },
            "CYPMD_ID": { "type": ["string", "null"] },
            "LAESTAB":  { "type": ["string", "null"] },
            "CampID_0": { "type": "integer" }
          }
        }
        """;

        var container = await SeedWindowAsync(windowId,
            ("data/8604070_pupils.json", "[{\"SURNAME\":\"Existing\"}]"),
            ("data/8604071_pupils.json", "[{\"SURNAME\":\"Other school\"}]"),
            ("ingress/nonincluded.csv", NonIncludedCsv),
            ("schema/strict.json", strictSchema));
        var originalFiles = await SnapshotAsync(container);

        IReadOnlyList<IngressDataset> datasets =
        [
            new("nonincluded", "nonincluded.csv", Checksum(NonIncludedCsv), "strict.json", Checksum(strictSchema), Included: false)
        ];

        var progress = await DrainAsync(Processor().ProcessAsync(
            windowId, CheckingExerciseType.PupilData, datasets, clearExistingFiles: true));

        Assert.True(progress[^1].IsError);

        var existingBlobNames = await ListBlobNamesAsync(container);
        Assert.Equal(new[] { "data/8604070_pupils.json", "data/8604071_pupils.json" },
            existingBlobNames.Where(name => name.StartsWith("data/", StringComparison.Ordinal)).Order());
        var after = await SnapshotAsync(container);
        foreach (var (name, content) in originalFiles)
            Assert.Equal(content, after[name]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Pupil_outputs_keep_their_complete_contract_and_existing_csv_summary(bool post16, bool exerciseScoped)
    {
        var windowId = Guid.NewGuid();
        Guid? exerciseId = exerciseScoped ? Guid.NewGuid() : null;
        var schema = post16 ? IncludedSchema : Ks4Schema;
        var csv = IncludedCsv + "500003,Green,Chris,8604071,9900000003,402\n";
        var container = await SeedWindowAsync(windowId,
            ("ingress/included.csv", csv), ("schema/included.json", schema),
            ("ingress/nonincluded.csv", NonIncludedCsv), ("schema/nonincluded.json", NonIncludedSchema),
            ("unrelated/keep.txt", "Existing unrelated content"));
        var originalFiles = await SnapshotAsync(container);
        List<IngressDataset> datasets =
            [new("included", "included.csv", Checksum(csv), "included.json", Checksum(schema), Included: post16 ? true : null)];
        if (post16)
            datasets.Add(new("nonincluded", "nonincluded.csv", Checksum(NonIncludedCsv), "nonincluded.json", Checksum(NonIncludedSchema), Included: false));

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData,
            datasets, clearExistingFiles: true, checkingExerciseId: exerciseId));

        Assert.False(progress[^1].IsError, progress[^1].Message);
        var after = await SnapshotAsync(container);
        foreach (var (name, content) in originalFiles)
            Assert.Equal(content, after[name]);

        var prefix = exerciseId is { } id ? $"exercises/{id}/data/" : "data/";
        Assert.Equal(new[] { prefix + "8604070_pupils.json", prefix + "8604071_pupils.json" },
            after.Keys.Where(name => name.Contains("/data/", StringComparison.Ordinal) || name.StartsWith("data/", StringComparison.Ordinal)).Order());
        var ids = new HashSet<Guid>();
        foreach (var school in new[] { "8604070", "8604071" })
        {
            var actual = JArray.Parse(Encoding.UTF8.GetString(after[prefix + school + "_pupils.json"]));
            foreach (var pupil in actual.Children<JObject>())
            {
                var pupilId = Guid.Parse(pupil["Id"]!.Value<string>()!);
                Assert.NotEqual(Guid.Empty, pupilId);
                Assert.True(ids.Add(pupilId));
                pupil.Remove("Id");
            }
            var expected = school == "8604070"
                ? JArray.Parse("""[{"CYPMD_ID":"500001","SURNAME":"Smith","FORENAMES":"Alice","LAESTAB":"8604070","ULN":"9900000001","P_INCL":501}]""")
                : JArray.Parse("""[{"CYPMD_ID":"500003","SURNAME":"Green","FORENAMES":"Chris","LAESTAB":"8604071","ULN":"9900000003","P_INCL":402}]""");
            if (post16)
            {
                ((JObject)expected[0])["INCLUDED"] = true;
                ((JObject)expected[0])["INCLUDABLE"] = false;
                if (school == "8604070")
                    expected.Add(JObject.Parse("""{"CYPMD_ID":"500002","SURNAME":"Jones","FORENAMES":"Bob","LAESTAB":"8604070","ULN":"9900000002","CampID_0":"C0","INCLUDED":false,"INCLUDABLE":true}"""));
            }
            Assert.True(JToken.DeepEquals(expected, actual), $"Unexpected pupil output for {school}: {actual}");
        }

        var summaryPrefix = exerciseId is { } summaryId ? $"exercises/{summaryId}/logs/summary_" : $"{windowId}_summary_";
        var summary = Assert.Single(after.Keys, name => name.StartsWith(summaryPrefix, StringComparison.Ordinal) && name.EndsWith(".csv", StringComparison.Ordinal));
        Assert.Equal($"LAESTAB,RecordsProcessed\n8604070,{(post16 ? 2 : 1)}\n8604071,1\n\nTotal LAESTAB,2\nTotal records,{(post16 ? 3 : 2)}\n",
            Encoding.UTF8.GetString(after[summary]).Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Validation_only_preserves_every_blob_on_success_and_failure(bool invalid, bool exerciseScoped)
    {
        var windowId = Guid.NewGuid();
        Guid? exerciseId = exerciseScoped ? Guid.NewGuid() : null;
        var prefix = exerciseId is { } id ? $"exercises/{id}/" : "";
        var csv = invalid ? IncludedCsv.Replace(",501\n", ",not-an-integer\n") : IncludedCsv;
        var container = await SeedWindowAsync(windowId,
            ("ingress/pupils.csv", csv), ("schema/ks4.json", Ks4Schema),
            (prefix + "data/8604070_pupils.json", "[{\"SURNAME\":\"Existing\"}]"),
            (exerciseScoped ? prefix + "logs/summary_existing.csv" : $"{windowId}_summary_existing.csv", "Existing summary"),
            (exerciseScoped ? prefix + "logs/error_log.txt" : $"{windowId}_error_log.txt", "Existing errors"));
        var before = await SnapshotAsync(container);

        var progress = await DrainAsync(Processor().ProcessAsync(windowId, CheckingExerciseType.PupilData,
            [new("pupils", "pupils.csv", Checksum(csv), "ks4.json", Checksum(Ks4Schema), Included: null)],
            validateOnly: true, clearExistingFiles: true, checkingExerciseId: exerciseId));

        Assert.Equal(invalid, progress[^1].IsError);
        var after = await SnapshotAsync(container);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (name, content) in before)
            Assert.Equal(content, after[name]);
    }

    private static async Task<Dictionary<string, byte[]>> SnapshotAsync(BlobContainerClient container)
    {
        var snapshot = new Dictionary<string, byte[]>();
        await foreach (var blob in container.GetBlobsAsync())
            snapshot.Add(blob.Name, (await container.GetBlobClient(blob.Name).DownloadContentAsync()).Value.Content.ToArray());
        return snapshot;
    }
}
