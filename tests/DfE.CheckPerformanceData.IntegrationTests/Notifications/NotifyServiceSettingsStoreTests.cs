using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The admin-entered Notify settings row: seeded once by its migration, saved under an
/// optimistic concurrency check, and audited explicitly (never through PortalDbContext's
/// automatic audit, because the protected API key must never reach audit_entries).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotifyServiceSettingsStoreTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static string ValidKey() => $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";

    public Task InitializeAsync() => Task.CompletedTask;

    // Every test leaves the shared row back at its seeded state, since NotifyServiceSettingsRow
    // is a genuine singleton (id = 1) shared by the whole test run — including Version, reset
    // directly by raw SQL rather than through the store, so it never trips the concurrency check
    // it exists to enforce and so FreshDatabase_HasTheSeededRow_SendingOff sees version 0
    // regardless of what other tests in this class ran first.
    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlInterpolatedAsync(
            $"""
             UPDATE notify_service_settings SET
                 api_key_protected = NULL, api_key_name = NULL, api_key_last4 = NULL,
                 api_key_set_at_utc = NULL, api_key_set_by = NULL,
                 generic_email_template_id = NULL, reply_to_id = NULL,
                 sending_enabled = false, updated_at_utc = NULL, updated_by = NULL, version = 0
             WHERE id = 1
             """);
    }

    private NotifyServiceSettingsStore BuildStore(
        out ServiceProvider provider, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserService>(new FakeCurrentUserService());
        services.AddDbContext<PortalDbContext>(o =>
        {
            o.UseNpgsql(fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure());
            if (interceptor is not null) o.AddInterceptors(interceptor);
        });
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        services.AddDataProtection();
        provider = services.BuildServiceProvider();

        var ctx = provider.GetRequiredService<IPortalDbContext>();
        return new NotifyServiceSettingsStore(ctx, provider.GetRequiredService<IDataProtectionProvider>(), TimeProvider.System);
    }

    // The outbox asks before each email whether sending is still on. The row is already loaded in
    // the same scope, so the answer must come from the database, not from that loaded row.
    [Fact]
    public async Task IsSendingEnabled_SeesASwitchMadeElsewhere_AfterTheRowWasLoaded()
    {
        var store = BuildStore(out var provider);
        await using var _ = provider;
        Assert.False((await store.GetAsync()).SendingEnabled);
        Assert.False(await store.IsSendingEnabledAsync());

        await using (var other = fixture.CreateContext())
        {
            await other.Database.ExecuteSqlRawAsync("UPDATE notify_service_settings SET sending_enabled = true WHERE id = 1");
        }
        Assert.True(await store.IsSendingEnabledAsync());

        await using (var other = fixture.CreateContext())
        {
            await other.Database.ExecuteSqlRawAsync("UPDATE notify_service_settings SET sending_enabled = false WHERE id = 1");
        }
        Assert.False(await store.IsSendingEnabledAsync());
    }

    // The runtime reads the snapshot again for each outbox row, so a key replaced or removed while
    // a pass is running must show. The row is already loaded in the same scope; the snapshot has to
    // come from the database, not from that tracked row.
    [Fact]
    public async Task Get_SeesAKeyChangedElsewhere_AfterTheRowWasLoaded()
    {
        var store = BuildStore(out var provider);
        await using var _ = provider;
        var before = await store.GetAsync();
        Assert.False(before.HasApiKey);

        await using (var other = fixture.CreateContext())
        {
            await other.Database.ExecuteSqlRawAsync(
                "UPDATE notify_service_settings SET api_key_protected = 'x', api_key_last4 = 'ab12', version = version + 1 WHERE id = 1");
        }

        var after = await store.GetAsync();
        Assert.True(after.HasApiKey);
        Assert.Equal("ab12", after.ApiKeyLast4);
        Assert.Equal(before.Version + 1, after.Version);
    }

    // Another admin saves between this read and this write. The save reports a conflict, and the
    // refused change (the bumped version and its audit row) must not stay tracked for the next save.
    [Fact]
    public async Task SaveThatLosesARace_ReportsAConflict_AndLeavesNothingTracked()
    {
        var race = new RacingWrite<NotifyServiceSettingsRow>(fixture.ConnectionString, _ => (
            "UPDATE notify_service_settings SET version = version + 1 WHERE id = 1", []));
        var store = BuildStore(out var provider, race);
        await using var _ = provider;
        var version = (await store.GetAsync()).Version;

        var result = await store.SetSendingAsync(true, version, "admin-1");

        Assert.True(result.ConcurrencyConflict);
        var ctx = provider.GetRequiredService<IPortalDbContext>();
        Assert.DoesNotContain(ctx.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
    }

    [Fact]
    public async Task FreshDatabase_HasTheSeededRow_SendingOff()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;

        var snapshot = await store.GetAsync();

        Assert.False(snapshot.SendingEnabled);
        Assert.False(snapshot.HasApiKey);
        Assert.Equal(0, snapshot.Version);
    }

    [Fact]
    public async Task SetApiKey_StoresOnlyTheProtectedValueNameAndLast4()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var key = ValidKey();

        var result = await store.SetApiKeyAsync(key, expectedVersion: 0, userId: "admin-1");
        Assert.False(result.ConcurrencyConflict);

        var snapshot = await store.GetAsync();
        Assert.True(snapshot.HasApiKey);
        Assert.Equal("my-service", snapshot.ApiKeyName);
        Assert.Equal(key[^4..], snapshot.ApiKeyLast4);
        Assert.Equal("admin-1", snapshot.ApiKeySetBy);
        Assert.NotNull(snapshot.ApiKeySetAtUtc);
    }

    [Fact]
    public async Task SetApiKey_ProtectedValueDoesNotContainTheKey()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var key = ValidKey();

        await store.SetApiKeyAsync(key, expectedVersion: 0, userId: "admin-1");

        var snapshot = await store.GetAsync();
        Assert.DoesNotContain(key, snapshot.ApiKeyProtected, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetApiKey_WritesApiKeySetAudit_WithNoKeyMaterial()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var key = ValidKey();

        await store.SetApiKeyAsync(key, expectedVersion: 0, userId: "admin-1");

        await using var ctx = fixture.CreateContext();
        var audit = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotifyServiceSettings" && a.Action == "ApiKeySet")
            .OrderByDescending(a => a.Id)
            .FirstAsync();

        Assert.DoesNotContain(key, audit.NewValues, StringComparison.Ordinal);
        Assert.Contains("my-service", audit.NewValues);
        Assert.Contains(key[^4..], audit.NewValues);
    }

    [Fact]
    public async Task NoAutomaticAuditRowIsWrittenForTheSettingsRow()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;

        await store.SetApiKeyAsync(ValidKey(), expectedVersion: 0, userId: "admin-1");

        await using var ctx = fixture.CreateContext();
        var automaticShapeAudits = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotifyServiceSettingsRow")
            .ToListAsync();
        Assert.Empty(automaticShapeAudits);
    }

    [Fact]
    public async Task RemoveApiKey_ClearsAllKeyColumns_AndAudits()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var afterSet = await store.SetApiKeyAsync(ValidKey(), expectedVersion: 0, userId: "admin-1");

        var result = await store.RemoveApiKeyAsync(
            afterSet.NewVersion, userId: "admin-2", fallsBackToConfiguration: true);
        Assert.False(result.ConcurrencyConflict);

        var snapshot = await store.GetAsync();
        Assert.False(snapshot.HasApiKey);
        Assert.Null(snapshot.ApiKeyName);
        Assert.Null(snapshot.ApiKeyLast4);
        Assert.Null(snapshot.ApiKeyProtected);

        await using var ctx = fixture.CreateContext();
        Assert.True(await ctx.AuditEntries.AnyAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "ApiKeyRemoved"));
    }

    [Fact]
    public async Task RemoveApiKey_AuditsTheCallerSSuppliedFallbackState_NotAlwaysTrue()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var afterSet = await store.SetApiKeyAsync(ValidKey(), expectedVersion: 0, userId: "admin-1");

        var result = await store.RemoveApiKeyAsync(
            afterSet.NewVersion, userId: "admin-2", fallsBackToConfiguration: false);
        Assert.False(result.ConcurrencyConflict);

        await using var ctx = fixture.CreateContext();
        var audit = await ctx.AuditEntries.SingleAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "ApiKeyRemoved");
        Assert.Contains("\"fallsBackToConfiguration\":false", audit.NewValues);
    }

    [Fact]
    public async Task SetIds_AuditsFromAndTo()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        var templateId = Guid.NewGuid().ToString();
        var replyToId = Guid.NewGuid().ToString();

        var result = await store.SetIdsAsync(templateId, replyToId, expectedVersion: 0, userId: "admin-1");
        Assert.False(result.ConcurrencyConflict);

        var snapshot = await store.GetAsync();
        Assert.Equal(templateId, snapshot.GenericEmailTemplateId, ignoreCase: true);
        Assert.Equal(replyToId, snapshot.ReplyToId, ignoreCase: true);

        await using var ctx = fixture.CreateContext();
        var audit = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotifyServiceSettings" && a.Action == "IdsChanged")
            .OrderByDescending(a => a.Id)
            .FirstAsync();
        Assert.Contains(templateId, audit.NewValues, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(replyToId, audit.NewValues, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetSending_AuditsOnOrOff()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;

        var onResult = await store.SetSendingAsync(true, expectedVersion: 0, userId: "admin-1");
        var offResult = await store.SetSendingAsync(false, expectedVersion: onResult.NewVersion, userId: "admin-1");
        Assert.False(offResult.ConcurrencyConflict);

        await using var ctx = fixture.CreateContext();
        Assert.True(await ctx.AuditEntries.AnyAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "SendingTurnedOn"));
        Assert.True(await ctx.AuditEntries.AnyAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "SendingTurnedOff"));
    }

    [Fact]
    public async Task StaleVersion_ReturnsConcurrencyConflict_AndChangesNothing()
    {
        var store = BuildStore(out var provider);
        using var _ = provider;
        await store.SetIdsAsync(Guid.NewGuid().ToString(), null, expectedVersion: 0, userId: "admin-1");

        // expectedVersion 0 is now stale — the row moved to version 1 above.
        var result = await store.SetSendingAsync(true, expectedVersion: 0, userId: "admin-2");

        Assert.True(result.ConcurrencyConflict);

        var snapshot = await store.GetAsync();
        Assert.False(snapshot.SendingEnabled);
        Assert.Equal(1, snapshot.Version);
    }
}
