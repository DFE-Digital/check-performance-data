using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Web.Impersonation;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Impersonation;

public sealed class ImpersonationPreviewStoreTests
{
    private const string Binding = "admin-binding";
    private const string Generation = "generation";

    // Production shares one Data Protection key ring across replicas, so every replica here does too.
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    [Fact]
    public async Task Values_WrittenOnOneReplica_AreReadOnAnother()
    {
        var cache = new RecordingDistributedCache();
        var firstReplica = CreateStore(cache);
        await firstReplica.LoadAsync(Binding, Generation, default);
        firstReplica.Set("request_window", [1, 2, 3]);
        await firstReplica.SaveAsync(default);

        var secondReplica = CreateStore(cache);
        await secondReplica.LoadAsync(Binding, Generation, default);

        Assert.True(secondReplica.TryGet("request_window", out var value));
        Assert.Equal(new byte[] { 1, 2, 3 }, value);
    }

    [Fact]
    public async Task Journey_ReadOnASecondReplica_StillHasTheChangeAndTheWindow()
    {
        var cache = new RecordingDistributedCache();
        var windowId = Guid.NewGuid();
        var firstReplica = CreateStore(cache);
        await firstReplica.LoadAsync(Binding, Generation, default);
        new ImpersonationPreviewSession(new TestSession(), firstReplica).SetRequestState(windowId,
            new RequestState
            {
                SelectedWhatToChange = WhatToChange.Remove,
                CheckingWindow = Window(windowId)
            });
        await firstReplica.SaveAsync(default);

        var secondReplica = CreateStore(cache);
        await secondReplica.LoadAsync(Binding, Generation, default);
        var journey = new ImpersonationPreviewSession(new TestSession(), secondReplica).GetRequestState(windowId);

        // JourneyController.IsSessionReady requires both values, so the journey can start.
        Assert.Equal(WhatToChange.Remove, journey.SelectedWhatToChange);
        Assert.Equal(windowId, journey.CheckingWindow?.Id);
    }

    [Fact]
    public async Task Values_AreIsolatedByBindingAndGeneration()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        store.Set("request_window", [1, 2, 3]);
        await store.SaveAsync(default);

        var otherBinding = CreateStore(cache);
        await otherBinding.LoadAsync("other-admin", Generation, default);
        Assert.False(otherBinding.TryGet("request_window", out _));

        var otherGeneration = CreateStore(cache);
        await otherGeneration.LoadAsync(Binding, "other-generation", default);
        Assert.False(otherGeneration.TryGet("request_window", out _));
    }

    [Fact]
    public async Task EveryEntry_ExpiresAfterFifteenMinutesWithoutAccess()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        store.Set("request_window", [1]);
        await store.SaveEvidenceAsync([9, 9, 9], default);
        await store.SaveAsync(default);

        Assert.NotEmpty(cache.WrittenOptions);
        Assert.All(cache.WrittenOptions.Values,
            options => Assert.Equal(TimeSpan.FromMinutes(15), options.SlidingExpiration));
    }

    [Fact]
    public async Task StoredState_DoesNotContainThePlaintextAnswer()
    {
        const string marker = "PUPIL-NAME-IN-PLAINTEXT";
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        store.Set("request_window", Encoding.UTF8.GetBytes(marker));
        await store.SaveAsync(default);

        Assert.NotEmpty(cache.Values);
        Assert.All(cache.Values.Values, value => Assert.DoesNotContain(marker, Encoding.UTF8.GetString(value)));
    }

    [Fact]
    public async Task State_ProtectedByAnotherKeyRing_FailsClosed()
    {
        var cache = new RecordingDistributedCache();
        var writer = new DistributedImpersonationPreviewStore(cache, new EphemeralDataProtectionProvider());
        await writer.LoadAsync(Binding, Generation, default);
        writer.Set("request_window", [1]);
        await writer.SaveAsync(default);

        var reader = CreateStore(cache);

        await Assert.ThrowsAsync<CryptographicException>(() => reader.LoadAsync(Binding, Generation, default));
    }

    [Fact]
    public async Task A_request_that_changes_nothing_writes_nothing()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        store.Set("request_window", [1]);
        await store.SaveAsync(default);
        var writes = cache.WriteCount;

        var secondReplica = CreateStore(cache);
        await secondReplica.LoadAsync(Binding, Generation, default);
        await secondReplica.SaveAsync(default);

        Assert.Equal(writes, cache.WriteCount);
    }

    [Fact]
    public async Task RemoveSession_RemovesValuesAndEvidenceOnEveryReplica()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        store.Set("request_window", [1]);
        var storedName = await store.SaveEvidenceAsync([2], default);
        await store.SaveAsync(default);

        await store.RemoveSessionAsync(Binding, Generation, default);

        var secondReplica = CreateStore(cache);
        await secondReplica.LoadAsync(Binding, Generation, default);
        Assert.Empty(secondReplica.GetKeys());
        Assert.False(secondReplica.TryGet("request_window", out _));
        Assert.Null(await secondReplica.GetEvidenceAsync(storedName, default));
        Assert.False(store.TryGet("request_window", out _));
    }

    [Fact]
    public async Task RemoveSession_StillRemovesTheRecordWhenTheKeyRingCannotReadIt()
    {
        var cache = new RecordingDistributedCache();
        var writer = new DistributedImpersonationPreviewStore(cache, new EphemeralDataProtectionProvider());
        await writer.LoadAsync(Binding, Generation, default);
        writer.Set("request_window", [1]);
        await writer.SaveAsync(default);

        var replicaWithAnotherKeyRing = CreateStore(cache);
        await replicaWithAnotherKeyRing.RemoveSessionAsync(Binding, Generation, default);

        Assert.Empty(cache.Values);
        var freshReplica = CreateStore(cache);
        await freshReplica.LoadAsync(Binding, Generation, default);
        Assert.Empty(freshReplica.GetKeys());
    }

    [Fact]
    public async Task Evidence_IsScopedToThePreviewAndCanBeRemoved()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        var content = new byte[] { 9, 8, 7 };

        var storedName = await store.SaveEvidenceAsync(content, default);
        await store.SaveAsync(default);

        Assert.True(Guid.TryParseExact(storedName, "N", out _));
        Assert.Equal(content, await store.GetEvidenceAsync(storedName, default));

        var otherBinding = CreateStore(cache);
        await otherBinding.LoadAsync("other-admin", Generation, default);
        Assert.Null(await otherBinding.GetEvidenceAsync(storedName, default));

        await store.RemoveEvidenceAsync(storedName, default);
        Assert.Null(await store.GetEvidenceAsync(storedName, default));
    }

    [Fact]
    public async Task PreviewSession_RoutesRequestStateToTheStoreAndOtherKeysToTheInnerSession()
    {
        var store = CreateStore(new RecordingDistributedCache());
        await store.LoadAsync(Binding, Generation, default);
        var inner = new TestSession();
        var preview = new ImpersonationPreviewSession(inner, store);
        var journeyBytes = new byte[] { 4, 5, 6 };

        preview.Set("request_window", journeyBytes);
        preview.Set("other-key", [7]);

        Assert.False(inner.TryGetValue("request_window", out _));
        Assert.True(preview.TryGetValue("request_window", out var restoredJourney));
        Assert.Equal(journeyBytes, restoredJourney);
        Assert.True(inner.TryGetValue("other-key", out var ordinaryValue));
        Assert.Equal(new byte[] { 7 }, ordinaryValue);
        Assert.Contains("request_window", preview.Keys);
    }

    [Fact]
    public async Task PreviewSession_ClearRemovesThePreviewRecordAndClearsTheInnerSession()
    {
        var cache = new RecordingDistributedCache();
        var store = CreateStore(cache);
        await store.LoadAsync(Binding, Generation, default);
        var inner = new TestSession();
        var preview = new ImpersonationPreviewSession(inner, store);
        preview.Set("request_window", [1]);
        preview.Set("other-key", [2]);
        await store.SaveAsync(default);

        preview.Clear();
        await store.SaveAsync(default);

        Assert.Empty(preview.Keys);
        Assert.False(preview.TryGetValue("request_window", out _));
        Assert.False(inner.TryGetValue("other-key", out _));

        var secondReplica = CreateStore(cache);
        await secondReplica.LoadAsync(Binding, Generation, default);
        Assert.False(secondReplica.TryGet("request_window", out _));
    }

    [Fact]
    public async Task The_store_refuses_writes_before_it_loads()
    {
        var store = CreateStore(new RecordingDistributedCache());

        Assert.False(store.TryGet("request_window", out _));
        Assert.Throws<InvalidOperationException>(() => store.Set("request_window", [1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveEvidenceAsync([1], default));
    }

    private DistributedImpersonationPreviewStore CreateStore(IDistributedCache cache) => new(cache, _protection);

    private static CheckingWindowDto Window(Guid windowId) => new()
    {
        Id = windowId,
        Title = "Test window",
        StartDate = new DateTime(2026, 1, 1),
        EndDate = new DateTime(2026, 6, 30),
        KeyStage = KeyStages.KS4,
        CheckingWindowType = CheckingWindowType.KS4June
    };

    // Keeps every entry this store writes, so a test can inspect the protected bytes and the
    // expiry policy without knowing the store's key format.
    private sealed class RecordingDistributedCache : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner =
            new(Options.Create(new MemoryDistributedCacheOptions()));

        public Dictionary<string, byte[]> Values { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DistributedCacheEntryOptions> WrittenOptions { get; } = new(StringComparer.Ordinal);
        public int WriteCount { get; private set; }

        public byte[]? Get(string key) => _inner.Get(key);

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _inner.GetAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            Record(key, value, options);
            _inner.Set(key, value, options);
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options,
            CancellationToken token = default)
        {
            Record(key, value, options);
            return _inner.SetAsync(key, value, options, token);
        }

        public void Refresh(string key) => _inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => _inner.RefreshAsync(key, token);

        public void Remove(string key)
        {
            Values.Remove(key);
            WrittenOptions.Remove(key);
            _inner.Remove(key);
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Values.Remove(key);
            WrittenOptions.Remove(key);
            return _inner.RemoveAsync(key, token);
        }

        private void Record(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            Values[key] = value;
            WrittenOptions[key] = options;
            WriteCount++;
        }
    }

    private sealed class TestSession : ISession
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);
        public bool IsAvailable => true;
        public string Id => "test-session";
        public IEnumerable<string> Keys => _values.Keys;
        public void Clear() => _values.Clear();
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _values.Remove(key);
        public void Set(string key, byte[] value) => _values[key] = value.ToArray();

        public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value)
        {
            if (_values.TryGetValue(key, out var found))
            {
                value = found.ToArray();
                return true;
            }

            value = null;
            return false;
        }
    }
}
