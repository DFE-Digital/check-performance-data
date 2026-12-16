using System.Security.Cryptography;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The key HmacRecipientHasher uses to hash a test-send recipient's address. Generated the first
/// time anything asks for it, protected with Data Protection and stored in <c>protected_keys</c>
/// rather than configured, so there is no Key Vault secret to provision before typed test sends
/// work. Singleton: once read, the key never changes for the life of the process, so every caller
/// after the first shares one cached value with no further database round trip.
///
/// Both hosts resolve this from the shared Data Protection key ring (see
/// DataProtectionRegistration), so whichever process generates the row first, every other
/// process — and every other replica — can read it straight back. A process that cannot read it
/// has the wrong key ring: it throws <see cref="RecipientHashKeyUnreadableException"/> and never
/// replaces the row.
/// </summary>
public sealed class RecipientHashKeyStore : IRecipientHashKeyStore
{
    internal const string Purpose = "notification-recipient-hash";
    private const string ProtectorName = "DfE.CheckPerformanceData.Notifications.RecipientHashKey.v1";
    private const string AuditEntityType = "RecipientHashKey";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDataProtectionProvider _dataProtection;
    private readonly TimeProvider _clock;
    private readonly ILogger<RecipientHashKeyStore> _logger;
    private readonly string _purpose;

    // Serialises the first read in this process: without it, N concurrent callers on a cold
    // process would each attempt their own insert round trip at once. The database itself still
    // converges correctly either way (ON CONFLICT DO NOTHING), this just keeps one process from
    // doing the work more than once.
    private readonly SemaphoreSlim _firstUseLock = new(1, 1);
    private byte[]? _cached;

    public RecipientHashKeyStore(
        IServiceScopeFactory scopeFactory,
        IDataProtectionProvider dataProtection,
        TimeProvider clock,
        ILogger<RecipientHashKeyStore> logger)
        : this(scopeFactory, dataProtection, clock, logger, Purpose)
    {
    }

    // Internal: lets each concurrency/unreadable-row test in RecipientHashKeyStoreTests use its own
    // row, rather than every test in the suite converging on the one production purpose and
    // racing each other for it.
    internal RecipientHashKeyStore(
        IServiceScopeFactory scopeFactory,
        IDataProtectionProvider dataProtection,
        TimeProvider clock,
        ILogger<RecipientHashKeyStore> logger,
        string purpose)
    {
        _scopeFactory = scopeFactory;
        _dataProtection = dataProtection;
        _clock = clock;
        _logger = logger;
        _purpose = purpose;
    }

    public async Task<byte[]> GetAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } cachedBeforeLock) return cachedBeforeLock;

        await _firstUseLock.WaitAsync(cancellationToken);
        try
        {
            if (_cached is { } cachedAfterLock) return cachedAfterLock;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
            var protector = _dataProtection.CreateProtector(ProtectorName);

            var row = await db.ProtectedKeys.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Purpose == _purpose, cancellationToken);

            if (row is null)
            {
                row = await CreateAsync(db, protector, cancellationToken);
            }

            try
            {
                _cached = protector.Unprotect(Convert.FromBase64String(row.ProtectedValue));
                return _cached;
            }
            // FormatException means the stored text isn't even valid Base64 (row-level
            // corruption); CryptographicException means it decoded but won't decrypt. Either way
            // this process cannot read the key that the other processes use. Fail closed: a
            // replacement written from here would split the key between processes (rate-limit
            // windows restart, audit hashes stop matching). An operator replaces it on purpose.
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                _logger.LogError(ex,
                    "The recipient-hash key in protected_keys ({Purpose}) cannot be read with this process's Data Protection key ring. " +
                    "Check that every host uses the shared key ring. To replace the key, delete the row and restart every host.",
                    _purpose);
                throw new RecipientHashKeyUnreadableException(_purpose, ex);
            }
        }
        finally
        {
            _firstUseLock.Release();
        }
    }

    private async Task<ProtectedKey> CreateAsync(
        IPortalDbContext db, IDataProtector protector, CancellationToken cancellationToken)
    {
        var generated = RandomNumberGenerator.GetBytes(32);
        var protectedValue = Convert.ToBase64String(protector.Protect(generated));
        var createdAt = _clock.GetUtcNow().UtcDateTime;

        // ON CONFLICT DO NOTHING: every replica of both hosts can race to be first without a lock,
        // and only the one whose insert actually lands writes the audit row below.
        var affected = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO protected_keys (purpose, protected_value, created_at_utc)
             VALUES ({_purpose}, {protectedValue}, {createdAt})
             ON CONFLICT (purpose) DO NOTHING
             """,
            cancellationToken);

        if (affected > 0)
        {
            await AuditCreatedAsync(db, cancellationToken);
        }

        // Whichever row won — this process's own insert or a concurrent one that landed first —
        // every caller converges on it by re-selecting rather than trusting its own generated bytes.
        return await db.ProtectedKeys.AsNoTracking().SingleAsync(x => x.Purpose == _purpose, cancellationToken);
    }

    private async Task AuditCreatedAsync(IPortalDbContext db, CancellationToken cancellationToken)
    {
        db.AuditEntries.Add(new AuditEntry
        {
            EntityType = AuditEntityType,
            EntityId = _purpose,
            Action = "Created",
            NewValues = "{}",
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = "system"
        });

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>The stored recipient-hash key cannot be read with this process's Data Protection key
/// ring. Nothing that hashes a recipient can run until the key ring is fixed or the key is
/// replaced.</summary>
public sealed class RecipientHashKeyUnreadableException(string purpose, Exception inner)
    : InvalidOperationException($"The recipient-hash key '{purpose}' cannot be read with this key ring.", inner);
