using DfE.CheckPerformanceData.Application.RulesConfig;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Infrastructure.RulesEngine;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.RulesEngine;

/// <summary>
/// Behavioural tests for <see cref="RulesConfigSeeder"/> — the worker's startup self-seeder
/// that uploads the image-bundled rules-config JSON to storage when the blobs are absent,
/// upgrades the stored <c>rules.json</c> when the bundled seed's version is strictly newer,
/// and restores the seed over a stored config that fails validation against the current
/// catalogue regardless of version.
/// </summary>
public sealed class RulesConfigSeederTests : IDisposable
{
    private const string RulesBlobName = "rules.json";
    private const string LookupsBlobName = "country-languages.json";
    private static readonly string RulesContent = RulesJsonWithVersion("2026.06.11-01");
    private static readonly string LookupsContent = LookupsJsonWithVersion("2026.06.11-01");

    private readonly string _seedDir;
    private readonly IRulesConfigStore _store = Substitute.For<IRulesConfigStore>();

    public RulesConfigSeederTests()
    {
        _seedDir = Path.Combine(Path.GetTempPath(), "cypd-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_seedDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_seedDir)) Directory.Delete(_seedDir, recursive: true);
    }

    private void WriteSeedFile(string name, string content) =>
        File.WriteAllText(Path.Combine(_seedDir, name), content);

    private void SetStored(RulesConfigType type, string content, string etag = "etag-1") =>
        _store.ReadAsync(type, Arg.Any<CancellationToken>())
            .Returns(new RulesConfigBlob(content, etag));

    private void SetMissing(RulesConfigType type) =>
        _store.ReadAsync(type, Arg.Any<CancellationToken>())
            .Throws(new RulesConfigNotFoundException("absent"));

    // A minimal rule set that passes RuleSetValidator (one outcome, terminal otherwise branch) —
    // required wherever the seeder's stored-config validity gate must NOT fire.
    private static string RulesJsonWithVersion(string version) =>
        $$"""
        { "version": "{{version}}", "updatedAt": "2026-06-11T12:00:00Z", "outcomes": [
          { "key": "Inclusion", "label": "Inclusion", "rules": [
            { "id": "INC-DEF", "status": "Scrutiny", "when": "otherwise" }
          ] }
        ] }
        """;

    private static string LookupsJsonWithVersion(string version) =>
        $$"""{ "version": "{{version}}", "countries": { "FR": ["French"] } }""";

    // Parses fine but references a field the current catalogue no longer declares — the shape a
    // stored config takes after a schema migration ships (e.g. keyStage → checkingWindowType).
    private static string SupersededSchemaRulesJson(string version) =>
        $$"""
        { "version": "{{version}}", "updatedAt": "2026-06-11T12:00:00Z", "outcomes": [
          { "key": "Inclusion", "label": "Inclusion", "rules": [
            { "id": "INC-KS4", "status": "AutoApproved", "when": { "field": "keyStage", "eq": "KS4" } },
            { "id": "INC-DEF", "status": "Scrutiny", "when": "otherwise" }
          ] }
        ] }
        """;

    private RulesConfigSeeder NewSeeder(bool seedOnStartup = true)
    {
        var options = Options.Create(new BlobRulesProviderOptions
        {
            RulesBlobName = RulesBlobName,
            LookupsBlobName = LookupsBlobName,
            SeedDirectory = _seedDir,
            SeedOnStartup = seedOnStartup
        });
        return new RulesConfigSeeder(_store, new RuleSetValidator(), new LookupsValidator(), options,
            NullLogger<RulesConfigSeeder>.Instance);
    }

    // --- create-when-missing (unchanged semantics) ---

    [Fact]
    public async Task StartAsync_SeedsBothBlobs_FromBundledFiles_WhenMissing()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetMissing(RulesConfigType.Rules);
        SetMissing(RulesConfigType.Lookups);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Rules, RulesContent, null, Arg.Any<CancellationToken>());
        await _store.Received(1).WriteAsync(RulesConfigType.Lookups, LookupsContent, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_SkipsWriteAndDoesNotThrow_WhenSeedFileMissing()
    {
        // Seed dir is empty (no files written) — nothing to upload.
        SetMissing(RulesConfigType.Rules);
        SetMissing(RulesConfigType.Lookups);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_SwallowsConflict_FromConcurrentSeed()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetMissing(RulesConfigType.Rules);
        SetMissing(RulesConfigType.Lookups);
        _store.WriteAsync(Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Is<string?>(e => e == null), Arg.Any<CancellationToken>())
            .Throws(new RulesConfigConflictException("seeded by another instance"));

        // Must not bubble out of StartAsync — that would crash the host.
        await NewSeeder().StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StartAsync_SkipsSeed_WhenExistenceCheckFailsUnexpectedly()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        WriteSeedFile(LookupsBlobName, LookupsContent);
        _store.ReadAsync(Arg.Any<RulesConfigType>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("transient storage blip"));

        // Best-effort: a non-404 error must not block startup and must not risk an overwrite.
        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNothing_WhenSeedingDisabled()
    {
        WriteSeedFile(RulesBlobName, RulesContent);

        await NewSeeder(seedOnStartup: false).StartAsync(CancellationToken.None);

        await _store.DidNotReceive().ReadAsync(Arg.Any<RulesConfigType>(), Arg.Any<CancellationToken>());
        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // --- version-gated rules upgrade ---

    [Fact]
    public async Task StartAsync_UpgradesRules_WhenBundledVersionNewer()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.05.14-01"), etag: "etag-1");
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        // If-Match on the ETag just read — never an unconditional overwrite.
        await _store.Received(1).WriteAsync(RulesConfigType.Rules, RulesContent, "etag-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeRules_WhenVersionsEqual()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.06.11-01"));
        SetStored(RulesConfigType.Lookups, LookupsContent);

        // Idempotent restarts: same version must not rewrite the blob every startup.
        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeRules_WhenStoredVersionNewer()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.06.12-094500"));
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeRules_WhenStoredIsSameDayAdminSave()
    {
        // Seeds use yyyy.MM.dd-NN, admin saves yyyy.MM.dd-HHmmss. The suffixes must compare
        // numerically: ordinal string comparison would rank "-99" above "-134502".
        WriteSeedFile(RulesBlobName, RulesJsonWithVersion("2026.06.11-99"));
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.06.11-134502"));
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_UpgradesRules_WhenBundledSeedDatedAfterStoredAdminSave()
    {
        // An admin save stamps yyyy.MM.dd-HHmmss, which outranks a seed dated the same day.
        // A seed whose date is later therefore still reaches an environment whose blob an
        // admin (or an E2E admin test) stamped the day before. This is the remedy when a
        // same-day admin save blocks a same-day seed change.
        WriteSeedFile(RulesBlobName, RulesJsonWithVersion("2026.06.12-01"));
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.06.11-134502"), etag: "etag-2");
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(
            RulesConfigType.Rules, RulesJsonWithVersion("2026.06.12-01"), "etag-2", Arg.Any<CancellationToken>());
    }

    // --- invalid-stored override: version precedence yields to catalogue validity ---

    [Fact]
    public async Task StartAsync_RestoresSeed_WhenStoredVersionNewerButInvalidUnderCatalogue()
    {
        // A config saved under a superseded schema outranks the seed by version (admin/E2E saves
        // stamp HHmmss) but can only cold-fallback — the seeder must restore the bundled seed.
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, SupersededSchemaRulesJson("2026.06.12-100812"), etag: "etag-9");
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Rules, RulesContent, "etag-9", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotRestoreSeed_WhenStoredInvalidButBundledSeedAlsoInvalid()
    {
        // Replacing one invalid config with another gains nothing; leave the stored blob alone.
        WriteSeedFile(RulesBlobName, SupersededSchemaRulesJson("2026.06.11-01"));
        SetStored(RulesConfigType.Rules, SupersededSchemaRulesJson("2026.06.12-100812"));
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_UpgradesRules_WhenStoredVersionMissing()
    {
        // Admin saves always stamp a parseable version, so an unversioned blob is not an
        // admin artefact — restoring the known-good seed is the recovery path.
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, """{ "outcomes": [] }""", etag: "etag-2");
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Rules, RulesContent, "etag-2", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_UpgradesRules_WhenStoredJsonUnparseable()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, "not json at all", etag: "etag-3");
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Rules, RulesContent, "etag-3", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeRules_WhenBundledVersionUnparseable()
    {
        // A malformed seed must never clobber a live blob.
        WriteSeedFile(RulesBlobName, RulesJsonWithVersion("v1.0"));
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.05.14-01"));
        SetStored(RulesConfigType.Lookups, LookupsContent);

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            Arg.Any<RulesConfigType>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_SwallowsConflict_WhenUpgradeWriteLosesEtagRace()
    {
        WriteSeedFile(RulesBlobName, RulesContent);
        SetStored(RulesConfigType.Rules, RulesJsonWithVersion("2026.05.14-01"), etag: "etag-1");
        SetStored(RulesConfigType.Lookups, LookupsContent);
        _store.WriteAsync(RulesConfigType.Rules, Arg.Any<string>(), "etag-1", Arg.Any<CancellationToken>())
            .Throws(new RulesConfigConflictException("admin saved between read and write"));

        // The concurrent writer's content is fresher; must not bubble or retry unconditionally.
        await NewSeeder().StartAsync(CancellationToken.None);
    }

    // --- version-gated country-languages upgrade ---

    [Fact]
    public async Task StartAsync_UpgradesLookups_WhenBundledVersionNewer()
    {
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups, LookupsJsonWithVersion("2026.05.14-01"), etag: "etag-7");

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Lookups, LookupsContent, "etag-7", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeLookups_WhenVersionsEqual()
    {
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups, LookupsJsonWithVersion("2026.06.11-01"));

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            RulesConfigType.Lookups, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeLookups_WhenStoredIsLaterAdminSave()
    {
        // An admin save on the same day as the seed stamps a later HHmmss suffix, so it survives.
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups, LookupsJsonWithVersion("2026.06.11-093000"));

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            RulesConfigType.Lookups, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_UpgradesLookups_WhenStoredHasNoVersion()
    {
        // A stored map in the flat format has no version, so the seed replaces it.
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups, """{ "DE": ["German"] }""", etag: "etag-3");

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Lookups, LookupsContent, "etag-3", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_RestoresLookupsSeed_WhenStoredHasANullLanguageList()
    {
        // A hand-edited null must not stop worker start-up. The seeder restores the seed.
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups,
            """{ "version": "2027.01.01-01", "countries": { "FR": null } }""", etag: "etag-5");

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Lookups, LookupsContent, "etag-5", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_RestoresLookupsSeed_WhenStoredVersionNewerButInvalid()
    {
        WriteSeedFile(LookupsBlobName, LookupsContent);
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups,
            """{ "version": "2027.01.01-01", "countries": { "DE": [] } }""", etag: "etag-4");

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.Received(1).WriteAsync(RulesConfigType.Lookups, LookupsContent, "etag-4", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_DoesNotUpgradeLookups_WhenBundledVersionUnparseable()
    {
        WriteSeedFile(LookupsBlobName, """{ "countries": { "FR": ["French"] } }""");
        SetStored(RulesConfigType.Rules, RulesContent);
        SetStored(RulesConfigType.Lookups, LookupsJsonWithVersion("2026.05.14-01"));

        await NewSeeder().StartAsync(CancellationToken.None);

        await _store.DidNotReceive().WriteAsync(
            RulesConfigType.Lookups, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
