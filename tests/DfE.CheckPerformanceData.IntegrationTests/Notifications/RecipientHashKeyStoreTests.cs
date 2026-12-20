using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The recipient-hash key needs no configuration: it is generated the first time anything asks
/// for it, encrypted with the shared Data Protection ring, and every subsequent reader — in
/// either host, any replica — converges on the one row.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class RecipientHashKeyStoreTests(PostgresFixture fixture)
{
    // Each test gets its own purpose, so the tests in this class never contend for the same row
    // (and never see a row an earlier test in the same run already created). Kept short: the
    // column is varchar(100), and a full test method name plus a GUID would overflow it.
    private static string FreshPurpose() => $"test-{Guid.NewGuid():N}";

    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserService>(new FakeCurrentUserService());
        services.AddDbContext<PortalDbContext>(o =>
            o.UseNpgsql(fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure()));
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        services.AddDataProtection();
        return services.BuildServiceProvider();
    }

    private RecipientHashKeyStore Store(ServiceProvider provider, string purpose) => new(
        provider.GetRequiredService<IServiceScopeFactory>(),
        provider.GetRequiredService<IDataProtectionProvider>(),
        TimeProvider.System,
        NullLogger<RecipientHashKeyStore>.Instance,
        purpose);

    [Fact]
    public async Task FirstUse_CreatesOneEncryptedRow_AndAuditsCreatedOnce()
    {
        var purpose = FreshPurpose();
        using var provider = BuildProvider();
        var store = Store(provider, purpose);

        var key = await store.GetAsync(CancellationToken.None);

        Assert.Equal(32, key.Length);

        await using var ctx = fixture.CreateContext();
        var rows = await ctx.ProtectedKeys.Where(x => x.Purpose == purpose).ToListAsync();
        Assert.Single(rows);

        var audits = await ctx.AuditEntries
            .Where(a => a.EntityType == "RecipientHashKey" && a.EntityId == purpose && a.Action == "Created")
            .ToListAsync();
        Assert.Single(audits);
    }

    [Fact]
    public async Task StoredValue_IsNotTheRawKey()
    {
        var purpose = FreshPurpose();
        using var provider = BuildProvider();
        var store = Store(provider, purpose);

        var key = await store.GetAsync(CancellationToken.None);

        await using var ctx = fixture.CreateContext();
        var row = await ctx.ProtectedKeys.SingleAsync(x => x.Purpose == purpose);

        Assert.DoesNotContain(Convert.ToHexString(key), row.ProtectedValue, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(key), row.ProtectedValue, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondStore_ReadsTheSameKey()
    {
        var purpose = FreshPurpose();
        using var providerA = BuildProvider();
        using var providerB = BuildProvider();

        var keyA = await Store(providerA, purpose).GetAsync(CancellationToken.None);
        var keyB = await Store(providerB, purpose).GetAsync(CancellationToken.None);

        Assert.Equal(keyA, keyB);
    }

    [Fact]
    public async Task ConcurrentFirstUseAcrossEightStores_AllConvergeOnOneKey_AndOneRow()
    {
        var purpose = FreshPurpose();
        var providers = Enumerable.Range(0, 8).Select(_ => BuildProvider()).ToList();
        try
        {
            var stores = providers.Select(p => Store(p, purpose)).ToList();

            var keys = await Task.WhenAll(stores.Select(s => s.GetAsync(CancellationToken.None)));

            Assert.All(keys, k => Assert.Equal(keys[0], k));

            await using var ctx = fixture.CreateContext();
            var rows = await ctx.ProtectedKeys.Where(x => x.Purpose == purpose).ToListAsync();
            Assert.Single(rows);

            var audits = await ctx.AuditEntries
                .Where(a => a.EntityType == "RecipientHashKey" && a.EntityId == purpose && a.Action == "Created")
                .ToListAsync();
            Assert.Single(audits);
        }
        finally
        {
            foreach (var p in providers) p.Dispose();
        }
    }

    // Fail closed: a key that will not decrypt means this process has the wrong Data Protection key
    // ring (a worker started against another ring, say). Replacing it would split the key between
    // processes: rate-limit windows would restart and audit hashes stop matching. So the store
    // refuses, and leaves the row for the processes that can read it. An operator replaces the key
    // on purpose (see docs/adrs/0007-notification-outbox.md, "Replacing the recipient-hash key").
    [Theory]
    [InlineData("undecryptable")]
    [InlineData("not-base64")]
    public async Task UnreadableRow_Throws_AndLeavesTheRowAsItWas(string kind)
    {
        var purpose = FreshPurpose();
        var stored = kind == "not-base64"
            ? "not-base64-at-all!!!"
            : Convert.ToBase64String("not-a-real-protected-payload"u8.ToArray());

        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.ProtectedKeys.Add(new DfE.CheckPerformanceData.Persistence.Entities.ProtectedKey
            {
                Purpose = purpose,
                ProtectedValue = stored,
                CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var store = Store(provider, purpose);

        await Assert.ThrowsAsync<RecipientHashKeyUnreadableException>(() => store.GetAsync(CancellationToken.None));
        // Not cached: the next call asks again rather than reusing a failure or a key.
        await Assert.ThrowsAsync<RecipientHashKeyUnreadableException>(() => store.GetAsync(CancellationToken.None));

        await using var ctx = fixture.CreateContext();
        var row = await ctx.ProtectedKeys.SingleAsync(x => x.Purpose == purpose);
        Assert.Equal(stored, row.ProtectedValue);
        Assert.False(await ctx.AuditEntries.AnyAsync(
            a => a.EntityType == "RecipientHashKey" && a.EntityId == purpose && a.Action == "Replaced"));
    }

    // The operator's replacement: delete the row. The next process to ask generates a new key.
    [Fact]
    public async Task AfterTheUnreadableRowIsDeleted_TheNextReadCreatesANewKey()
    {
        var purpose = FreshPurpose();
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.ProtectedKeys.Add(new DfE.CheckPerformanceData.Persistence.Entities.ProtectedKey
            {
                Purpose = purpose,
                ProtectedValue = Convert.ToBase64String("not-a-real-protected-payload"u8.ToArray()),
                CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var store = Store(provider, purpose);
        await Assert.ThrowsAsync<RecipientHashKeyUnreadableException>(() => store.GetAsync(CancellationToken.None));

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.ProtectedKeys.Where(x => x.Purpose == purpose).ExecuteDeleteAsync();
        }

        Assert.Equal(32, (await store.GetAsync(CancellationToken.None)).Length);
    }

    [Fact]
    public async Task ProtectedKeyChanges_WriteNoAutomaticAuditEntry()
    {
        var purpose = FreshPurpose();
        using var provider = BuildProvider();
        var store = Store(provider, purpose);

        await store.GetAsync(CancellationToken.None);

        await using var ctx = fixture.CreateContext();
        // The only audit rows for this purpose are the explicit ones the store itself writes
        // (Created/Replaced) — PortalDbContext's automatic audit never fires for ProtectedKey.
        var automaticShapeAudits = await ctx.AuditEntries
            .Where(a => a.EntityType == nameof(DfE.CheckPerformanceData.Persistence.Entities.ProtectedKey))
            .ToListAsync();
        Assert.Empty(automaticShapeAudits);
    }
}
