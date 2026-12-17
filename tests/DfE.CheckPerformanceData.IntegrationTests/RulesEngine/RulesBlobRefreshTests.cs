using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.RulesConfig;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Infrastructure.RulesEngine;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.IntegrationTests.RulesEngine;

/// <summary>
/// Runs <see cref="AzureRulesBlobReader"/> and <see cref="BlobRulesProvider"/> against a real Blob
/// Storage API. Changes are saved with <see cref="BlobRulesConfigStore"/>, as the admin editor does.
/// </summary>
[Collection(nameof(AzuriteCollection))]
public sealed class RulesBlobRefreshTests : IAsyncLifetime
{
    private static readonly TimeSpan ReloadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly BlobRulesProviderOptions _options = new()
    {
        RulesBlobContainer = $"rules-{Guid.NewGuid():N}",
    };

    private readonly ManualClock _clock = new();
    private readonly BlobContainerClient _container;
    private readonly BlobRulesConfigStore _store;
    private readonly AzureRulesBlobReader _reader;

    public RulesBlobRefreshTests(AzuriteFixture fixture)
    {
        var service = new BlobServiceClient(fixture.ConnectionString);
        _container = service.GetBlobContainerClient(_options.RulesBlobContainer);
        _store = new BlobRulesConfigStore(service, Options.Create(_options));
        _reader = new AzureRulesBlobReader(_container);
    }

    public async Task InitializeAsync()
    {
        await _store.WriteAsync(RulesConfigType.Rules, RulesJson("v1"), expectedETag: null);
        await _store.WriteAsync(RulesConfigType.Lookups, LookupsJson("AU", "English"), expectedETag: null);
    }

    public Task DisposeAsync() => _container.DeleteIfExistsAsync();

    [Fact]
    public async Task FetchAsync_UnchangedBlob_ReturnsNotModified()
    {
        var first = await _reader.FetchAsync(_options.RulesBlobName, null, CancellationToken.None);

        var second = await _reader.FetchAsync(_options.RulesBlobName, first.ETag, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Null(second.ErrorReason);
        Assert.True(second.IsNotModified);
        Assert.Equal(first.ETag, second.ETag);
    }

    [Fact]
    public async Task FetchAsync_ChangedBlob_ReturnsTheNewContent()
    {
        var first = await _reader.FetchAsync(_options.RulesBlobName, null, CancellationToken.None);
        await ChangeAsync(RulesConfigType.Rules, RulesJson("v2"));

        var second = await _reader.FetchAsync(_options.RulesBlobName, first.ETag, CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.Equal(RulesJson("v2"), second.Content);
        Assert.NotEqual(first.ETag, second.ETag);
    }

    [Fact]
    public async Task FetchAsync_MissingBlob_ReturnsAnError()
    {
        var first = await _reader.FetchAsync(_options.RulesBlobName, null, CancellationToken.None);
        await _container.DeleteBlobAsync(_options.RulesBlobName);

        var second = await _reader.FetchAsync(_options.RulesBlobName, first.ETag, CancellationToken.None);

        Assert.True(second.IsError);
        Assert.Contains("404", second.ErrorReason);
    }

    [Fact]
    public async Task RefreshAsync_BothBlobsUnchanged_StaysHealthyPastTheStalenessThreshold()
    {
        await using var provider = CreateProvider(_options, _clock);
        await provider.RefreshAsync(CancellationToken.None);

        AdvancePastStaleness();
        await provider.RefreshAsync(CancellationToken.None);

        Assert.Equal(RulesHealth.Healthy, provider.Current.Health);
        Assert.Equal("v1", provider.Current.Version);
    }

    [Fact]
    public async Task RefreshAsync_OnlyTheRulesChanged_LoadsThemAndKeepsTheLookups()
    {
        await using var provider = CreateProvider(_options, _clock);
        await provider.RefreshAsync(CancellationToken.None);
        await ChangeAsync(RulesConfigType.Rules, RulesJson("v2"));

        await provider.RefreshAsync(CancellationToken.None);

        Assert.Equal("v2", provider.Current.Version);
        Assert.True(provider.Current.Lookups.CountryHasOfficialLanguage("AU", "English"));
    }

    [Fact]
    public async Task RefreshAsync_OnlyTheLookupsChanged_LoadsThemAndKeepsTheRules()
    {
        await using var provider = CreateProvider(_options, _clock);
        await provider.RefreshAsync(CancellationToken.None);
        await ChangeAsync(RulesConfigType.Lookups, LookupsJson("FR", "French"));

        await provider.RefreshAsync(CancellationToken.None);

        Assert.True(provider.Current.Lookups.CountryHasOfficialLanguage("FR", "French"));
        Assert.Equal("v1", provider.Current.Version);
    }

    [Fact]
    public async Task RefreshAsync_RealFailurePastTheStalenessThreshold_MarksTheRulesStale()
    {
        await using var provider = CreateProvider(_options, _clock);
        await provider.RefreshAsync(CancellationToken.None);
        await _container.DeleteBlobAsync(_options.RulesBlobName);

        AdvancePastStaleness();
        await provider.RefreshAsync(CancellationToken.None);

        Assert.Equal(RulesHealth.StaleLastKnownGood, provider.Current.Health);
        Assert.Equal("v1", provider.Current.Version);
    }

    [Fact]
    public async Task StartedProvider_LoadsARulesChangeWithoutARestart()
    {
        var options = new BlobRulesProviderOptions
        {
            RulesBlobContainer = _options.RulesBlobContainer,
            RefreshIntervalSeconds = 1,
        };
        await using var provider = CreateProvider(options, TimeProvider.System);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal("v1", provider.Current.Version);

        await ChangeAsync(RulesConfigType.Rules, RulesJson("v2"));

        using var timeout = new CancellationTokenSource(ReloadTimeout);
        while (provider.Current.Version != "v2")
        {
            await Task.Delay(PollInterval, timeout.Token);
        }

        Assert.Equal(RulesHealth.Healthy, provider.Current.Health);
    }

    private BlobRulesProvider CreateProvider(BlobRulesProviderOptions options, TimeProvider clock) =>
        new(_reader, new RuleSetValidator(), Options.Create(options), clock, NullLogger<BlobRulesProvider>.Instance);

    private async Task ChangeAsync(RulesConfigType type, string content)
    {
        var stored = await _store.ReadAsync(type);
        await _store.WriteAsync(type, content, stored.ETag);
    }

    private void AdvancePastStaleness() =>
        _clock.Advance(TimeSpan.FromSeconds(_options.StalenessWarningSeconds + 1));

    private static string RulesJson(string version) => $$"""
        {
          "version": "{{version}}",
          "updatedAt": "2026-05-14T10:00:00Z",
          "outcomes": [
            {
              "key": "Deceased",
              "label": "Deceased",
              "rules": [ { "id": "DEC-1", "status": "AutoApproved", "when": "otherwise" } ]
            }
          ]
        }
        """;

    private static string LookupsJson(string country, string language) => $$"""
        { "version": "2026.12.02-01", "countries": { "{{country}}": ["{{language}}"] } }
        """;

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 5, 14, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
