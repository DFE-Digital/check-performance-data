using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;

namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// Keeps impersonated journey state in the distributed cache that every web replica shares. One
/// Data Protection-protected record per binding and generation holds the journey values and the
/// names of its evidence files; each evidence file is its own protected entry, so a page read never
/// decrypts megabytes of evidence. Every entry expires after 15 minutes without access and is
/// removed when the impersonation generation ends.
/// </summary>
/// <remarks>
/// Scoped to one request: <see cref="LoadAsync"/> reads the record and the middleware calls
/// <see cref="SaveAsync"/> once, while it still holds the impersonation lock. That lock is the
/// cross-replica write serialiser, so a load-modify-save cannot lose another replica's write.
/// </remarks>
public sealed class DistributedImpersonationPreviewStore(
    IDistributedCache cache, IDataProtectionProvider protection) : IImpersonationPreviewStore
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);
    private static readonly DistributedCacheEntryOptions EntryOptions =
        new() { SlidingExpiration = IdleTimeout };

    private readonly IDataProtector _protector = protection.CreateProtector("CPD.Impersonation.Preview.v1");
    private string? _binding;
    private string? _generation;
    private PreviewRecord _record = new();
    private bool _modified;
    private bool _cleared;

    public async Task LoadAsync(string binding, string generation, CancellationToken cancellationToken)
    {
        _binding = binding;
        _generation = generation;
        _record = new PreviewRecord();
        _modified = false;
        _cleared = false;

        var bytes = await cache.GetAsync(RecordKey(binding, generation), cancellationToken);
        if (bytes is null) return;

        // A record that cannot be unprotected or read must fail closed, never become a journey
        // that shows another school's data or sends the administrator somewhere unexpected.
        _record = JsonSerializer.Deserialize<PreviewRecord>(_protector.Unprotect(bytes))
            ?? throw new InvalidOperationException("The impersonation preview state could not be read.");
        _record.Values = new Dictionary<string, byte[]>(_record.Values, StringComparer.Ordinal);
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (_binding is null || _generation is null) return;

        if (_cleared)
        {
            await DeleteAsync(_binding, _generation, _record, cancellationToken);
            _record = new PreviewRecord();
            _modified = false;
            return;
        }

        if (!_modified) return;

        var key = RecordKey(_binding, _generation);
        if (_record.IsEmpty)
        {
            await cache.RemoveAsync(key, cancellationToken);
        }
        else
        {
            await cache.SetAsync(key,
                _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(_record)), EntryOptions, cancellationToken);
        }

        _modified = false;
    }

    public bool TryGet(string key, out byte[]? value)
    {
        if (!_cleared && _record.Values.TryGetValue(key, out var stored))
        {
            value = stored.ToArray();
            return true;
        }

        value = null;
        return false;
    }

    public void Set(string key, byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        EnsureLoaded();
        _record.Values[key] = value.ToArray();
        _modified = true;
    }

    public void Remove(string key)
    {
        EnsureLoaded();
        if (_record.Values.Remove(key)) _modified = true;
    }

    public IReadOnlyCollection<string> GetKeys() => _cleared ? [] : _record.Values.Keys.ToArray();

    public void Clear()
    {
        EnsureLoaded();
        _cleared = true;
        _modified = true;
    }

    public async Task RemoveSessionAsync(string binding, string generation, CancellationToken cancellationToken)
    {
        var bytes = await cache.GetAsync(RecordKey(binding, generation), cancellationToken);
        // Removal must never fail on a record the key ring can no longer read: the record is
        // deleted either way, and unreadable evidence expires on its own.
        await DeleteAsync(binding, generation, TryReadRecord(bytes), cancellationToken);

        if (_binding == binding && _generation == generation)
        {
            _record = new PreviewRecord();
            _modified = false;
            _cleared = false;
        }
    }

    public async Task<string> SaveEvidenceAsync(byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        EnsureLoaded();

        var storedName = Guid.NewGuid().ToString("N");
        await cache.SetAsync(EvidenceKey(_binding!, _generation!, storedName),
            _protector.Protect(content), EntryOptions, cancellationToken);
        _record.EvidenceNames.Add(storedName);
        _modified = true;
        return storedName;
    }

    public async Task<byte[]?> GetEvidenceAsync(string storedName, CancellationToken cancellationToken)
    {
        EnsureLoaded();
        if (_cleared || !_record.EvidenceNames.Contains(storedName, StringComparer.Ordinal)) return null;

        var bytes = await cache.GetAsync(EvidenceKey(_binding!, _generation!, storedName), cancellationToken);
        return bytes is null ? null : _protector.Unprotect(bytes);
    }

    public async Task RemoveEvidenceAsync(string storedName, CancellationToken cancellationToken)
    {
        EnsureLoaded();
        await cache.RemoveAsync(EvidenceKey(_binding!, _generation!, storedName), cancellationToken);
        if (_record.EvidenceNames.Remove(storedName)) _modified = true;
    }

    private async Task DeleteAsync(string binding, string generation, PreviewRecord record,
        CancellationToken cancellationToken)
    {
        foreach (var storedName in record.EvidenceNames)
            await cache.RemoveAsync(EvidenceKey(binding, generation, storedName), cancellationToken);
        await cache.RemoveAsync(RecordKey(binding, generation), cancellationToken);
    }

    private PreviewRecord TryReadRecord(byte[]? bytes)
    {
        if (bytes is null) return new PreviewRecord();
        try
        {
            return JsonSerializer.Deserialize<PreviewRecord>(_protector.Unprotect(bytes)) ?? new PreviewRecord();
        }
        catch (CryptographicException)
        {
            return new PreviewRecord();
        }
    }

    private void EnsureLoaded()
    {
        if (_binding is null || _generation is null)
            throw new InvalidOperationException("The impersonation preview store is not loaded.");
    }

    private static string RecordKey(string binding, string generation) =>
        $"impersonation-preview:{binding}:{generation}";

    private static string EvidenceKey(string binding, string generation, string storedName) =>
        $"impersonation-preview:{binding}:{generation}:evidence:{storedName}";

    private sealed class PreviewRecord
    {
        public Dictionary<string, byte[]> Values { get; set; } = new(StringComparer.Ordinal);

        public List<string> EvidenceNames { get; set; } = [];

        [JsonIgnore]
        public bool IsEmpty => Values.Count == 0 && EvidenceNames.Count == 0;
    }
}
