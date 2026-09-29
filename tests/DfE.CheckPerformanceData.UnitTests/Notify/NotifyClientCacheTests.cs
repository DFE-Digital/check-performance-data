using System.Collections.Concurrent;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Notify.Interfaces;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// NotifyClientCache holds one (key hash, client) pair for the whole process, rebuilding the SDK
// client only when the effective key actually changes. These tests pin the memoisation contract
// and the specific race the cache used to be able to lose: a fast-path reader must never observe
// one key's hash paired with another key's client, which is why the pair is held as one atomic
// reference rather than as two separately-written fields.
public sealed class NotifyClientCacheTests
{
    [Fact]
    public void GetOrCreate_SameKeyAcrossScopes_ReusesOneSdkClient()
    {
        var factory = Substitute.For<INotifyClientFactory>();
        factory.Create(Arg.Any<string>()).Returns(_ => Substitute.For<IAsyncNotificationClient>());
        var cache = new NotifyClientCache(factory);
        var key = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var first = cache.GetOrCreate(key);
        var second = cache.GetOrCreate(key);

        Assert.Same(first, second);
        factory.Received(1).Create(key);
    }

    [Fact]
    public void GetOrCreate_AKeyChange_BuildsANewClient_AndStopsUsingTheOld()
    {
        var factory = Substitute.For<INotifyClientFactory>();
        factory.Create(Arg.Any<string>()).Returns(_ => Substitute.For<IAsyncNotificationClient>());
        var cache = new NotifyClientCache(factory);
        var keyA = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";
        var keyB = $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var clientA = cache.GetOrCreate(keyA);
        var clientB = cache.GetOrCreate(keyB);
        var clientBAgain = cache.GetOrCreate(keyB);

        Assert.NotSame(clientA, clientB);
        Assert.Same(clientB, clientBAgain);
        factory.Received(1).Create(keyA);
        factory.Received(1).Create(keyB);
    }

    [Fact]
    public void GetOrCreate_UnderConcurrentAlternatingKeys_NeverPairsOneKeysHashWithAnotherKeysClient()
    {
        // Best-effort concurrency proof rather than a deterministic reproduction: the bug this
        // guards (the hash and the client written and read as two separate non-atomic fields,
        // rather than one atomic pair) is a nanosecond-scale interleaving that cannot be forced
        // on demand. Many threads hammering two alternating keys gives every run a real chance of
        // observing a torn pair against the old implementation; it is deterministic in the other
        // direction — the fix makes a torn pair structurally impossible, so this never flakes red
        // once fixed.
        var factory = Substitute.For<INotifyClientFactory>();
        var cache = new NotifyClientCache(factory);
        var builtFor = new ConcurrentDictionary<IAsyncNotificationClient, string>();

        string[] keys =
        [
            $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}",
            $"my-service-{Guid.NewGuid()}-{Guid.NewGuid()}"
        ];

        foreach (var key in keys)
        {
            factory.Create(key).Returns(_ =>
            {
                var built = Substitute.For<IAsyncNotificationClient>();
                builtFor[built] = key;
                return built;
            });
        }

        var mismatches = new ConcurrentBag<string>();
        Parallel.For(0, 20_000, i =>
        {
            var key = keys[i % keys.Length];
            var client = cache.GetOrCreate(key);
            if (builtFor.TryGetValue(GetInner(client), out var builtForKey) && builtForKey != key)
            {
                mismatches.Add("asked for a client for one key, got one built for another");
            }
        });

        Assert.Empty(mismatches);
    }

    private static IAsyncNotificationClient GetInner(NotifyEmailClient client)
    {
        var field = typeof(NotifyEmailClient).GetField("_inner",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (IAsyncNotificationClient)field.GetValue(client)!;
    }
}
