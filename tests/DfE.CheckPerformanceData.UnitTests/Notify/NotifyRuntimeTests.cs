using System.Reflection;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notify.Interfaces;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

/// <summary>
/// NotifyRuntime resolves the effective Notify configuration once per scope (one instance = one
/// scope) and shares an SDK client across scopes through the process-wide NotifyClientCache. These
/// tests build one or two NotifyRuntime instances directly, sharing a settings-store substitute
/// and a real NotifyClientCache the way DI would share them across a request or an outbox pass.
/// </summary>
public sealed class NotifyRuntimeTests
{
    private const string ProtectorName = "DfE.CheckPerformanceData.Notify.ApiKey.v1";
    private static readonly IDataProtectionProvider DataProtection = new EphemeralDataProtectionProvider();

    private static string Protect(string rawKey) => DataProtection.CreateProtector(ProtectorName).Protect(rawKey);

    private static NotifyServiceSettingsSnapshot AdminKeySnapshot(
        string rawKey, string name = "svc", bool sendingEnabled = true, string? templateId = null) => new(
        Version: 1, HasApiKey: true, ApiKeyProtected: Protect(rawKey),
        ApiKeyName: name, ApiKeyLast4: rawKey[^4..], ApiKeySetAtUtc: DateTime.UtcNow, ApiKeySetBy: "admin",
        GenericEmailTemplateId: templateId ?? Guid.NewGuid().ToString(), ReplyToId: null,
        SendingEnabled: sendingEnabled);

    private static NotifyServiceSettingsSnapshot NoKeySnapshot(bool sendingEnabled = true) => new(
        Version: 1, HasApiKey: false, ApiKeyProtected: null, ApiKeyName: null, ApiKeyLast4: null,
        ApiKeySetAtUtc: null, ApiKeySetBy: null, GenericEmailTemplateId: null, ReplyToId: null,
        SendingEnabled: sendingEnabled);

    private static NotifyRuntime BuildScope(
        INotifyServiceSettingsStore store, NotifyClientCache clientCache, bool useFake = false,
        ILogger<NotifyRuntime>? logger = null, IDevNotifyCapture? capture = null) => new(
        store, DataProtection,
        Options.Create(new NotifySettings { LinkBaseUrl = "https://example.gov.uk" }),
        new NotifyUseFakeSetting(useFake),
        clientCache, logger ?? NullLogger<NotifyRuntime>.Instance, NullLogger<DevConsoleNotifyEmailClient>.Instance,
        capture ?? DevNotifyCapture.Disabled);

    private static NotifyClientCache NewClientCache()
    {
        var factory = Substitute.For<INotifyClientFactory>();
        factory.Create(Arg.Any<string>()).Returns(_ => Substitute.For<IAsyncNotificationClient>());
        return new NotifyClientCache(factory);
    }

    [Fact]
    public async Task GetStateAsync_ReadsTheStoreOncePerScope_EvenAcrossSeveralCalls()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot());
        var sut = BuildScope(store, NewClientCache());

        await sut.GetStateAsync();
        await sut.GetStateAsync();
        await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        await store.Received(1).GetAsync(Arg.Any<CancellationToken>());
    }

    // The rest of the state stays fixed for the scope, but the switch is read again each time, so
    // an outbox pass in flight sees sending turned off.
    [Fact]
    public async Task IsSendingEnabledAsync_ReadsTheSwitchAgain_EachTime()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot(sendingEnabled: true));
        store.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(true, false);
        var sut = BuildScope(store, NewClientCache());
        await sut.GetStateAsync();

        Assert.True(await sut.IsSendingEnabledAsync());
        Assert.False(await sut.IsSendingEnabledAsync());
        Assert.True((await sut.GetStateAsync()).SendingEnabled);
    }

    [Fact]
    public async Task AKeyChangeSeenByTheStore_TakesEffectOnlyOnTheNextScope_NotTheCurrentOne()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var keyA = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        var keyB = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(keyA));
        var cache = NewClientCache();
        var firstScope = BuildScope(store, cache);

        var firstState = await firstScope.GetStateAsync();

        // The store now answers with a different key, but the scope already resolved shouldn't
        // see it — only a fresh scope does.
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(keyB));
        var stillFirstScopeState = await firstScope.GetStateAsync();
        var secondScope = BuildScope(store, cache);
        var secondScopeState = await secondScope.GetStateAsync();

        Assert.Equal(firstState.KeyLast4, stillFirstScopeState.KeyLast4);
        Assert.Equal(keyA[^4..], firstState.KeyLast4);
        Assert.Equal(keyB[^4..], secondScopeState.KeyLast4);
    }

    // An outbox pass can run for minutes inside one scope, so it asks for the state again before
    // each row. A key replaced meanwhile applies to the next row, with the client built from it.
    [Fact]
    public async Task RefreshAsync_ReadsTheStoreAgain_AndTheNextChannelUsesTheNewKey()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var keyA = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        var keyB = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(keyA));
        var sut = BuildScope(store, NewClientCache());
        var firstChannel = await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(keyB));
        var refreshed = await sut.RefreshAsync();
        var secondChannel = await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        Assert.Equal(keyB[^4..], refreshed.KeyLast4);
        Assert.False(secondChannel.IsMocked);
        Assert.NotSame(firstChannel.Client, secondChannel.Client);
        await store.Received(2).GetAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RefreshAsync_WhenTheKeyWasRemoved_HoldsTheOutbox_AndMocksDelivery()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key));
        var sut = BuildScope(store, NewClientCache());
        Assert.Equal(OutboxBehaviour.Send, (await sut.GetStateAsync()).Outbox);

        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot());
        var refreshed = await sut.RefreshAsync();
        var channel = await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        Assert.Equal(OutboxBehaviour.Hold, refreshed.Outbox);
        Assert.True(channel.IsMocked);
    }

    [Fact]
    public async Task SameKeyAcrossScopes_ReusesOneSdkClient()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key));
        var cache = NewClientCache();

        var firstScope = BuildScope(store, cache);
        var secondScope = BuildScope(store, cache);

        var firstChannel = await firstScope.GetChannelAsync(NotifyChannelPurpose.Delivery);
        var secondChannel = await secondScope.GetChannelAsync(NotifyChannelPurpose.Delivery);

        Assert.False(firstChannel.IsMocked);
        Assert.Same(firstChannel.Client, secondChannel.Client);
    }

    [Fact]
    public async Task Delivery_WhenSendingOff_IsMockedWithSendingOffReason()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key, sendingEnabled: false));
        var sut = BuildScope(store, NewClientCache());

        var channel = await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        Assert.True(channel.IsMocked);
        Assert.Equal(NotifyMockReason.SendingOff, channel.MockReason);
    }

    [Fact]
    public async Task Preview_WhenSendingOff_StillUsesTheRealClient_BecauseAPreviewSendsNothing()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key, sendingEnabled: false));
        var sut = BuildScope(store, NewClientCache());

        var channel = await sut.GetChannelAsync(NotifyChannelPurpose.Preview);

        Assert.False(channel.IsMocked);
    }

    [Fact]
    public async Task Status_WhenNoKey_HasNoStatusClient_AndIsMocked()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot());
        var sut = BuildScope(store, NewClientCache());

        var channel = await sut.GetChannelAsync(NotifyChannelPurpose.Status);

        Assert.True(channel.IsMocked);
        Assert.Null(channel.StatusClient);
    }

    [Fact]
    public async Task Status_WhenAKeyExists_HasAStatusClient_EvenWithSendingOff()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key, sendingEnabled: false));
        var sut = BuildScope(store, NewClientCache());

        var channel = await sut.GetChannelAsync(NotifyChannelPurpose.Status);

        Assert.False(channel.IsMocked);
        Assert.NotNull(channel.StatusClient);
    }

    [Fact]
    public async Task ModeChange_IsLoggedOncePerProcess_NotOncePerScope()
    {
        ResetProcessLoggedMode();
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot());
        var logger = Substitute.For<ILogger<NotifyRuntime>>();
        var cache = NewClientCache();

        // Two different scopes (a request and an outbox pass, say) resolving to the same mode:
        // only the first should log.
        await BuildScope(store, cache, logger: logger).GetStateAsync();
        await BuildScope(store, cache, logger: logger).GetStateAsync();

        var logCalls = logger.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ILogger.Log));
        Assert.Equal(1, logCalls);
    }

    [Fact]
    public async Task NothingLogged_EverContainsTheRawKey()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key));
        var logger = Substitute.For<ILogger<NotifyRuntime>>();
        var sut = BuildScope(store, NewClientCache(), logger: logger);

        await sut.GetChannelAsync(NotifyChannelPurpose.Delivery);

        foreach (var call in logger.ReceivedCalls())
        {
            var args = call.GetArguments();
            foreach (var arg in args)
            {
                Assert.DoesNotContain(key, arg?.ToString() ?? string.Empty, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task UnreadableStoredKey_LogsTheDecryptFailureOncePerProcess_NotOncePerScope()
    {
        ResetProcessDecryptErrorLogged();
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(new NotifyServiceSettingsSnapshot(
            Version: 1, HasApiKey: true, ApiKeyProtected: "not-decryptable-with-this-ring",
            ApiKeyName: "svc", ApiKeyLast4: "AB12", ApiKeySetAtUtc: DateTime.UtcNow, ApiKeySetBy: "admin",
            GenericEmailTemplateId: Guid.NewGuid().ToString(), ReplyToId: null, SendingEnabled: true));
        var logger = Substitute.For<ILogger<NotifyRuntime>>();
        var cache = NewClientCache();

        await BuildScope(store, cache, logger: logger).GetStateAsync();
        await BuildScope(store, cache, logger: logger).GetStateAsync();
        await BuildScope(store, cache, logger: logger).GetStateAsync();

        var errorLogs = logger.ReceivedCalls().Count(c =>
            c.GetMethodInfo().Name == nameof(ILogger.Log) &&
            (LogLevel)c.GetArguments()[0]! == LogLevel.Error);
        Assert.Equal(1, errorLogs);
    }

    [Fact]
    public async Task UnreadableStoredKey_LogsAgain_OnceTheKeyHasBeenReadableInBetween()
    {
        ResetProcessDecryptErrorLogged();
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var readableKey = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        var unreadable = new NotifyServiceSettingsSnapshot(
            Version: 1, HasApiKey: true, ApiKeyProtected: "not-decryptable-with-this-ring",
            ApiKeyName: "svc", ApiKeyLast4: "AB12", ApiKeySetAtUtc: DateTime.UtcNow, ApiKeySetBy: "admin",
            GenericEmailTemplateId: Guid.NewGuid().ToString(), ReplyToId: null, SendingEnabled: true);
        var logger = Substitute.For<ILogger<NotifyRuntime>>();
        var cache = NewClientCache();

        store.GetAsync(Arg.Any<CancellationToken>()).Returns(unreadable);
        await BuildScope(store, cache, logger: logger).GetStateAsync();

        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(readableKey));
        await BuildScope(store, cache, logger: logger).GetStateAsync();

        store.GetAsync(Arg.Any<CancellationToken>()).Returns(unreadable);
        await BuildScope(store, cache, logger: logger).GetStateAsync();

        var errorLogs = logger.ReceivedCalls().Count(c =>
            c.GetMethodInfo().Name == nameof(ILogger.Log) &&
            (LogLevel)c.GetArguments()[0]! == LogLevel.Error);
        Assert.Equal(2, errorLogs);
    }

    // With no key anywhere, the fake on the delivery channel records what it is given, so a test
    // can follow the real links.
    [Fact]
    public async Task Delivery_WithNoKey_GivesTheFakeTheDevelopmentCapture()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(NoKeySnapshot());
        var capture = Substitute.For<IDevNotifyCapture>();
        var channel = await BuildScope(store, NewClientCache(), useFake: true, capture: capture)
            .GetChannelAsync(NotifyChannelPurpose.Delivery);

        await channel.Client.SendEmailAsync("e2e@example.test", "t");

        Assert.True(channel.IsMocked);
        await capture.ReceivedWithAnyArgs(1).RecordAsync(default!, default!, default, default, default, default);
    }

    // A real key is in use, but delivery is mocked because sending is off. The fake then records
    // nothing: the capture is never on while a real key is in use.
    [Fact]
    public async Task Delivery_MockedWhileARealKeyIsInUse_DoesNotCapture()
    {
        var store = Substitute.For<INotifyServiceSettingsStore>();
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(AdminKeySnapshot(key, sendingEnabled: false));
        var capture = Substitute.For<IDevNotifyCapture>();
        var channel = await BuildScope(store, NewClientCache(), useFake: true, capture: capture)
            .GetChannelAsync(NotifyChannelPurpose.Delivery);

        await channel.Client.SendEmailAsync("e2e@example.test", "t");

        Assert.True(channel.IsMocked);
        await capture.DidNotReceiveWithAnyArgs().RecordAsync(default!, default!, default, default, default, default);
    }

    private static void ResetProcessLoggedMode()
    {
        var field = typeof(NotifyRuntime).GetField("_lastLoggedMode", BindingFlags.NonPublic | BindingFlags.Static)!;
        field.SetValue(null, -1);
    }

    private static void ResetProcessDecryptErrorLogged()
    {
        var field = typeof(NotifyRuntime).GetField(
            "_decryptErrorLogged", BindingFlags.NonPublic | BindingFlags.Static)!;
        field.SetValue(null, 0);
    }
}
