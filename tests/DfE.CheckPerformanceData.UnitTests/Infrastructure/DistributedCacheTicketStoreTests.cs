using System.Security.Claims;
using System.Text;
using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

// The ticket store keeps the authentication ticket server-side so the cookie carries only a key.
// See DistributedCacheTicketStore for why that matters at the ingress.
public sealed class DistributedCacheTicketStoreTests
{
    [Fact]
    public async Task StoreAsync_ReturnsAKeyThatRetrievesTheTicket()
    {
        var store = NewStore();
        var ticket = NewTicket("someone@example.gov.uk");

        var key = await store.StoreAsync(ticket);
        var retrieved = await store.RetrieveAsync(key);

        Assert.NotNull(retrieved);
        Assert.Equal(
            "someone@example.gov.uk",
            retrieved!.Principal.FindFirst(ClaimTypes.Email)?.Value);
    }

    [Fact]
    public async Task StoreAsync_IssuesADifferentKeyEveryTime()
    {
        var store = NewStore();

        var keys = new HashSet<string>();
        for (var i = 0; i < 50; i++)
        {
            keys.Add(await store.StoreAsync(NewTicket($"user{i}@example.gov.uk")));
        }

        Assert.Equal(50, keys.Count);
    }

    // The key is the whole credential once it is out of the cookie's protection, so it has to be
    // long and random rather than sequential or time-derived.
    [Fact]
    public async Task StoreAsync_IssuesAKeyWithMeaningfulEntropy()
    {
        var store = NewStore();

        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));
        var identifier = key[(key.IndexOf(':') + 1)..];

        Assert.True(
            identifier.Length >= 32,
            $"Session key identifier '{identifier}' is only {identifier.Length} characters.");
    }

    // The cache is shared with MVC session state in the same table, so ticket keys have to sit in
    // their own namespace or the two can collide.
    [Fact]
    public async Task StoreAsync_NamespacesTheKey()
    {
        var store = NewStore();

        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));

        Assert.StartsWith("auth-ticket:", key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_ReplacesTheTicketUnderTheSameKey()
    {
        var store = NewStore();
        var key = await store.StoreAsync(NewTicket("before@example.gov.uk"));

        await store.RenewAsync(key, NewTicket("after@example.gov.uk"));
        var retrieved = await store.RetrieveAsync(key);

        Assert.Equal(
            "after@example.gov.uk",
            retrieved!.Principal.FindFirst(ClaimTypes.Email)?.Value);
    }

    [Fact]
    public async Task RemoveAsync_DropsTheTicket()
    {
        var store = NewStore();
        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));

        await store.RemoveAsync(key);

        Assert.Null(await store.RetrieveAsync(key));
    }

    // A key that never existed, or whose entry has expired, must read as "not signed in" rather
    // than throw — the caller is the cookie handler on an ordinary request.
    [Fact]
    public async Task RetrieveAsync_ReturnsNullForAnUnknownKey()
    {
        var store = NewStore();

        Assert.Null(await store.RetrieveAsync("auth-ticket:does-not-exist"));
    }

    [Fact]
    public async Task RetrieveAsync_ReturnsNullForAKeyHoldingUnreadableBytes()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        await cache.SetAsync("auth-ticket:corrupt", [0x01, 0x02, 0x03]);

        Assert.Null(await store.RetrieveAsync("auth-ticket:corrupt"));
    }

    // The entry has to outlive the cookie presenting it, and the ticket's own absolute expiry is
    // the authority on when that is.
    //
    // Asserted against the options the store hands the cache rather than by waiting for a short
    // expiry to elapse: this host steps its wall clock backwards by a second or two, so any
    // assertion resting on a sub-five-second UtcNow margin fails intermittently for no product
    // reason. Reading back the requested expiry tests the same contract and cannot drift.
    [Fact]
    public async Task StoreAsync_ExpiresTheEntryWithTheTicket()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var ticket = NewTicket("someone@example.gov.uk");
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30);

        var key = await store.StoreAsync(ticket);

        // Compared against the ticket's own value rather than the local assigned to it:
        // AuthenticationProperties round-trips ExpiresUtc through an RFC1123 string, so what comes
        // back out is truncated to the second.
        Assert.Equal(ticket.Properties.ExpiresUtc, cache.LastOptionsFor(key)?.AbsoluteExpiration);
    }

    // Sliding expiration renews the ticket rather than reissuing it, so the stored entry has to
    // follow the new expiry — otherwise an active session is evicted at its original deadline.
    [Fact]
    public async Task RenewAsync_MovesTheEntryExpiryWithTheTicket()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));

        var renewed = NewTicket("someone@example.gov.uk");
        renewed.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(3);
        await store.RenewAsync(key, renewed);

        Assert.Equal(renewed.Properties.ExpiresUtc, cache.LastOptionsFor(key)?.AbsoluteExpiration);
    }

    // Without ExpiresUtc the store must still bound the entry, or a ticket with no expiry would
    // sit in the cache table forever.
    [Fact]
    public async Task StoreAsync_BoundsAnEntryWithNoExpiryOfItsOwn()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var ticket = NewTicket("someone@example.gov.uk");
        ticket.Properties.ExpiresUtc = null;

        var key = await store.StoreAsync(ticket);

        Assert.NotNull(await store.RetrieveAsync(key));
        Assert.NotNull(cache.LastOptionsFor(key)?.AbsoluteExpirationRelativeToNow);
    }

    // Moving the ticket out of the cookie moves the id, access and refresh tokens into a database
    // table that is inside the backups. Written in the clear that would put replayable credentials
    // into every backup copy, so the payload is encrypted at rest.
    [Fact]
    public async Task StoreAsync_DoesNotWriteTheTicketToTheCacheInTheClear()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var ticket = NewTicket("someone@example.gov.uk");
        ticket.Properties.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = "a-replayable-access-token" },
        ]);

        var key = await store.StoreAsync(ticket);
        var stored = await cache.GetAsync(key);

        Assert.NotNull(stored);
        Assert.DoesNotContain("a-replayable-access-token", Encoding.UTF8.GetString(stored!));
        Assert.DoesNotContain("someone@example.gov.uk", Encoding.UTF8.GetString(stored!));
    }

    // Encrypted at rest is only useful if it still round-trips — including the tokens the OIDC
    // handler needs for the end-session id_token_hint on sign-out.
    [Fact]
    public async Task RetrieveAsync_RestoresTheStoredTokens()
    {
        var store = NewStore();
        var ticket = NewTicket("someone@example.gov.uk");
        ticket.Properties.StoreTokens([
            new AuthenticationToken { Name = "id_token", Value = "the-id-token" },
        ]);

        var key = await store.StoreAsync(ticket);
        var retrieved = await store.RetrieveAsync(key);

        Assert.Equal("the-id-token", retrieved!.Properties.GetTokenValue("id_token"));
    }

    // A ticket protected under a different key ring must read as "not signed in", not as an
    // exception on an ordinary page load.
    [Fact]
    public async Task RetrieveAsync_ReturnsNullWhenTheTicketCannotBeUnprotected()
    {
        var cache = NewCache();
        var key = await NewStore(cache).StoreAsync(NewTicket("someone@example.gov.uk"));

        var underADifferentKeyRing = NewStore(cache, new EphemeralDataProtectionProvider());

        Assert.Null(await underADifferentKeyRing.RetrieveAsync(key));
    }

    // A ticket that cannot be read is a silent mass sign-out: after a key-ring change every user
    // is bounced to DfE Sign-in on every request. Logged so an administrator has something to see
    // in the application log, and dropped so it cannot be retried until it expires on its own.
    [Fact]
    public async Task RetrieveAsync_LogsAndDiscardsATicketItCannotRead()
    {
        var cache = NewCache();
        var log = new CapturingLogger();
        var key = await NewStore(cache).StoreAsync(NewTicket("someone@example.gov.uk"));

        var underADifferentKeyRing = NewStore(cache, new EphemeralDataProtectionProvider(), log);
        var result = await underADifferentKeyRing.RetrieveAsync(key);

        Assert.Null(result);
        Assert.Contains(log.Warnings, w => w.Contains("could not be read", StringComparison.Ordinal));
        Assert.Null(await cache.GetAsync(key));
    }

    // The cookie handler reuses the session key it read from the request, so a sign-in that
    // happens while a usable ticket is present rebinds that key to the new user. That is the
    // shape of session fixation and does not occur in ordinary use, so it is recorded.
    [Fact]
    public async Task RenewAsync_LogsWhenTheSessionIsReboundToADifferentUser()
    {
        var log = new CapturingLogger();
        var store = NewStore(logger: log);
        var key = await store.StoreAsync(NewTicket("attacker@example.gov.uk"));

        await store.RenewAsync(key, NewTicket("victim@example.gov.uk"));

        Assert.Contains(log.Warnings, w => w.Contains("different user", StringComparison.Ordinal));
    }

    // Sign-out removes the row. A request already in flight in another tab would otherwise renew
    // it straight back, undoing the sign-out and restoring access to any copy of that cookie.
    [Fact]
    public async Task RenewAsync_DoesNotResurrectATicketThatHasBeenRemoved()
    {
        var store = NewStore();
        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));
        await store.RemoveAsync(key);

        await store.RenewAsync(key, NewTicket("someone@example.gov.uk"));

        Assert.Null(await store.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewAsync_IsSilentForAnOrdinarySlidingRenewal()
    {
        var log = new CapturingLogger();
        var store = NewStore(logger: log);
        var key = await store.StoreAsync(NewTicket("someone@example.gov.uk"));

        await store.RenewAsync(key, NewTicket("someone@example.gov.uk"));

        Assert.Empty(log.Warnings);
    }

    // The PostgreSQL cache rejects an absolute expiry that is not in the future; the in-memory one
    // accepts it silently. Clamping here keeps that difference out of production.
    [Fact]
    public async Task StoreAsync_ClampsAnExpiryThatHasAlreadyPassed()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var ticket = NewTicket("someone@example.gov.uk");
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-5);

        var key = await store.StoreAsync(ticket);

        var options = cache.LastOptionsFor(key);
        Assert.Null(options?.AbsoluteExpiration);
        Assert.NotNull(options?.AbsoluteExpirationRelativeToNow);
    }

    [Fact]
    public async Task StoreAsync_EndsTheEarlierSessionOfTheSameUser()
    {
        var store = NewStore();
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));

        var current = await store.StoreAsync(NewTicketFor("user-1"));

        Assert.Null(await store.RetrieveAsync(earlier));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task StoreAsync_KeepsTheSessionOfAnotherUser()
    {
        var store = NewStore();
        var first = await store.StoreAsync(NewTicketFor("user-1"));

        var second = await store.StoreAsync(NewTicketFor("user-2"));

        Assert.NotNull(await store.RetrieveAsync(first));
        Assert.NotNull(await store.RetrieveAsync(second));
    }

    [Fact]
    public async Task RenewAsync_KeepsTheCurrentSessionOfTheUser()
    {
        var store = NewStore();
        var key = await store.StoreAsync(NewTicketFor("user-1"));

        await store.RenewAsync(key, NewTicketFor("user-1"));
        await store.RenewAsync(key, NewTicketFor("user-1"));

        Assert.NotNull(await store.RetrieveAsync(key));
    }

    [Fact]
    public async Task StoreAsync_EndsAnEarlierSessionThatWasRenewed()
    {
        var store = NewStore();
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));
        await store.RenewAsync(earlier, NewTicketFor("user-1"));

        await store.StoreAsync(NewTicketFor("user-1"));

        Assert.Null(await store.RetrieveAsync(earlier));
    }

    [Fact]
    public async Task RenewAsync_RemovesASessionThatIsNotTheCurrentSessionOfTheUser()
    {
        var cache = NewCache();
        var superseded = await NewStore(cache, singleSessionPerUser: false).StoreAsync(NewTicketFor("user-1"));
        var store = NewStore(cache);
        var current = await store.StoreAsync(NewTicketFor("user-1"));

        await store.RenewAsync(superseded, NewTicketFor("user-1"));

        Assert.Null(await store.RetrieveAsync(superseded));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task RenewAsync_OntoAnotherUsersSession_EndsTheEarlierSessionOfTheUserWhoSignsIn()
    {
        var store = NewStore();
        var earlierOfUser2 = await store.StoreAsync(NewTicketFor("user-2"));
        var sessionOfUser1 = await store.StoreAsync(NewTicketFor("user-1"));

        await store.RenewAsync(sessionOfUser1, NewTicketFor("user-2"));

        Assert.Null(await store.RetrieveAsync(earlierOfUser2));
        Assert.Equal(
            "user-2",
            (await store.RetrieveAsync(sessionOfUser1))!.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }

    // After user-2 signs in over the key of user-1, the record of user-1 still names that key.
    [Fact]
    public async Task StoreAsync_DoesNotEndASessionThatNowBelongsToAnotherUser()
    {
        var store = NewStore();
        var key = await store.StoreAsync(NewTicketFor("user-1"));
        await store.RenewAsync(key, NewTicketFor("user-2"));

        await store.StoreAsync(NewTicketFor("user-1"));

        Assert.Equal(
            "user-2",
            (await store.RetrieveAsync(key))?.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }

    [Fact]
    public async Task StoreAsync_WithSingleSessionOff_KeepsTheEarlierSession()
    {
        var store = NewStore(singleSessionPerUser: false);
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));

        var current = await store.StoreAsync(NewTicketFor("user-1"));

        Assert.NotNull(await store.RetrieveAsync(earlier));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task StoreAsync_LogsTheEndOfTheEarlierSession_WithTheUserIdAndNoSessionKey()
    {
        var log = new CapturingLogger();
        var store = NewStore(logger: log);
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));

        var current = await store.StoreAsync(NewTicketFor("user-1"));

        var entry = Assert.Single(log.Entries, e => e.EventId == SignInSessionLog.SessionEnded);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.StartsWith("Sign-in session ended", entry.Message, StringComparison.Ordinal);
        Assert.Contains("user-1", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(earlier, entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(current, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_LogsTheRemovalOfASupersededSession()
    {
        var cache = NewCache();
        var log = new CapturingLogger();
        var superseded = await NewStore(cache, singleSessionPerUser: false).StoreAsync(NewTicketFor("user-1"));
        var store = NewStore(cache, logger: log);
        await store.StoreAsync(NewTicketFor("user-1"));

        await store.RenewAsync(superseded, NewTicketFor("user-1"));

        var entry = Assert.Single(log.Entries, e => e.EventId == SignInSessionLog.SessionEnded);
        Assert.StartsWith("Sign-in session ended", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(superseded, entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFirstSignInAndItsRenewal_LogNothing()
    {
        var log = new CapturingLogger();
        var store = NewStore(logger: log);

        var key = await store.StoreAsync(NewTicketFor("user-1"));
        await store.RenewAsync(key, NewTicketFor("user-1"));

        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task StoreAsync_KeepsTheUserIdAndTheSessionKeyOutOfTheRecordInTheClear()
    {
        var cache = NewCache();
        var store = NewStore(cache);

        var key = await store.StoreAsync(NewTicketFor("user-1"));

        var recordKey = UserSessionIndex.CacheKeyFor("user-1");
        var record = await cache.GetAsync(recordKey);
        Assert.NotNull(record);
        Assert.StartsWith("auth-current:", recordKey, StringComparison.Ordinal);
        Assert.DoesNotContain("user-1", recordKey, StringComparison.Ordinal);
        Assert.DoesNotContain(key, Encoding.UTF8.GetString(record!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoreAsync_IgnoresARecordItCannotRead()
    {
        var cache = NewCache();
        await cache.SetAsync(
            UserSessionIndex.CacheKeyFor("user-1"),
            Encoding.UTF8.GetBytes("not a protected payload"),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        var store = NewStore(cache);

        var key = await store.StoreAsync(NewTicketFor("user-1"));

        Assert.NotNull(await store.RetrieveAsync(key));
    }

    [Fact]
    public async Task StoreAsync_StoresATicketThatHasNoUserId()
    {
        var store = NewStore();
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([], CookieAuthenticationDefaults.AuthenticationScheme)),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30) },
            CookieAuthenticationDefaults.AuthenticationScheme);

        var first = await store.StoreAsync(ticket);
        var second = await store.StoreAsync(ticket);

        Assert.NotNull(await store.RetrieveAsync(first));
        Assert.NotNull(await store.RetrieveAsync(second));
    }

    [Fact]
    public async Task StoreAsync_GivesTheRecordASlidingExpiryOfTheTicketLifetime()
    {
        var cache = NewCache();
        await NewStore(cache).StoreAsync(NewTicketFor("user-1", DateTimeOffset.UtcNow.AddMinutes(30)));

        var options = cache.LastOptionsFor(UserSessionIndex.CacheKeyFor("user-1"));

        Assert.NotNull(options);
        Assert.Null(options.AbsoluteExpiration);
        Assert.Null(options.AbsoluteExpirationRelativeToNow);
        Assert.InRange(options.SlidingExpiration!.Value, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task StoreAsync_GivesTheRecordOfAnExpiredTicketAPositiveSlidingExpiry()
    {
        var cache = NewCache();
        await NewStore(cache).StoreAsync(NewTicketFor("user-1", DateTimeOffset.UtcNow.AddMinutes(-5)));

        var options = cache.LastOptionsFor(UserSessionIndex.CacheKeyFor("user-1"));

        Assert.True(options!.SlidingExpiration > TimeSpan.Zero);
    }

    [Fact]
    public async Task RenewAsync_ExtendsTheRecordAndDoesNotWriteIt()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var key = await store.StoreAsync(NewTicketFor("user-1"));
        var record = UserSessionIndex.CacheKeyFor("user-1");

        await store.RenewAsync(key, NewTicketFor("user-1"));

        Assert.Equal(1, cache.WritesTo(record));
        Assert.Equal(1, cache.ExtensionsOf(record));
    }

    [Fact]
    public async Task ASessionThatHasNoRecord_StaysUntilItsFirstRenewalAfterANewSignIn()
    {
        var cache = NewCache();
        var unrecorded = await NewStore(cache, singleSessionPerUser: false).StoreAsync(NewTicketFor("user-1"));
        var store = NewStore(cache);

        await store.RenewAsync(unrecorded, NewTicketFor("user-1"));
        Assert.NotNull(await store.RetrieveAsync(unrecorded));
        Assert.Equal(0, cache.WritesTo(UserSessionIndex.CacheKeyFor("user-1")));

        var current = await store.StoreAsync(NewTicketFor("user-1"));
        await store.RenewAsync(unrecorded, NewTicketFor("user-1"));

        Assert.Null(await store.RetrieveAsync(unrecorded));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task ASignInBeforeARenewalWritesItsTicket_EndsTheRenewedSession()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));
        string? current = null;
        cache.BeforeWrite = async key =>
        {
            if (key != earlier || current is not null) return;
            current = "pending";
            current = await NewStore(cache).StoreAsync(NewTicketFor("user-1"));
        };

        await store.RenewAsync(earlier, NewTicketFor("user-1"));
        cache.BeforeWrite = null;

        Assert.NotNull(current);
        Assert.Null(await store.RetrieveAsync(earlier));
        await store.RenewAsync(current, NewTicketFor("user-1"));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task ASignInAfterARenewalChecksTheRecord_EndsTheRenewedSession()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));
        string? current = null;
        cache.BeforeExtension = async _ =>
        {
            if (current is not null) return;
            current = "pending";
            current = await NewStore(cache).StoreAsync(NewTicketFor("user-1"));
        };

        await store.RenewAsync(earlier, NewTicketFor("user-1"));
        cache.BeforeExtension = null;

        Assert.NotNull(current);
        Assert.Null(await store.RetrieveAsync(earlier));
        await store.RenewAsync(current, NewTicketFor("user-1"));
        Assert.NotNull(await store.RetrieveAsync(current));
    }

    [Fact]
    public async Task StoreAsync_RecordsTheNewSessionBeforeItRemovesTheEarlierOne()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));
        var record = UserSessionIndex.CacheKeyFor("user-1");
        bool? earlierWasLiveAtTheRecordWrite = null;
        cache.BeforeWrite = async key =>
        {
            if (key == record) earlierWasLiveAtTheRecordWrite = await cache.GetAsync(earlier) is not null;
        };

        await store.StoreAsync(NewTicketFor("user-1"));

        Assert.True(earlierWasLiveAtTheRecordWrite);
        Assert.Null(await store.RetrieveAsync(earlier));
    }

    [Fact]
    public async Task ASignInOrARenewalWithAnHttpContext_DoesNotSetTheSessionBinding()
    {
        var cache = NewCache();
        var store = NewStore(cache);
        var superseded = await NewStore(cache, singleSessionPerUser: false).StoreAsync(NewTicketFor("user-1"));
        var earlier = await store.StoreAsync(NewTicketFor("user-1"));
        var httpContext = new DefaultHttpContext();

        await store.StoreAsync(NewTicketFor("user-1"), httpContext, CancellationToken.None);
        await store.RenewAsync(superseded, NewTicketFor("user-1"), httpContext, CancellationToken.None);

        Assert.Null(await store.RetrieveAsync(earlier));
        Assert.False(httpContext.Items.ContainsKey(AuthenticatedSessionBinding.ItemKey));
    }

    private static AuthenticationTicket NewTicket(string email)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Email, email), new Claim(ClaimTypes.NameIdentifier, email)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30) },
            CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static AuthenticationTicket NewTicketFor(string userId, DateTimeOffset? expiresUtc = null)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { ExpiresUtc = expiresUtc ?? DateTimeOffset.UtcNow.AddMinutes(30) },
            CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static RecordingCache NewCache() => new();

    private static DistributedCacheTicketStore NewStore(
        IDistributedCache? cache = null,
        IDataProtectionProvider? dataProtection = null,
        ILogger<DistributedCacheTicketStore>? logger = null,
        bool singleSessionPerUser = true) =>
        new(cache ?? NewCache(),
            dataProtection ?? SharedDataProtection,
            logger ?? NullLogger<DistributedCacheTicketStore>.Instance,
            Options.Create(new AuthenticationTicketStoreOptions { SingleSessionPerUser = singleSessionPerUser }));

    // One provider across a test's stores, so two stores in the same test can read each other's
    // tickets exactly as two pods sharing the persisted key ring do.
    private static readonly IDataProtectionProvider SharedDataProtection =
        new EphemeralDataProtectionProvider();

    // Captures warning-level messages so the log-on-failure behaviour can be asserted rather
    // than taken on trust. The real sink is an ILoggerProvider, so anything written here reaches
    // the admin application-log surface in the running app.
    private sealed class CapturingLogger : ILogger<DistributedCacheTicketStore>
    {
        public List<string> Warnings { get; } = [];
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            Entries.Add((logLevel, eventId, message));
            if (logLevel >= LogLevel.Warning) Warnings.Add(message);
        }
    }

    // MemoryDistributedCache with the entry options captured, so the expiry assertions can look at
    // what the store actually asked for rather than only at what survived.
    private sealed class RecordingCache : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner = new(
            Options.Create(new MemoryDistributedCacheOptions()));

        private readonly Dictionary<string, DistributedCacheEntryOptions> _options = [];
        private readonly Dictionary<string, int> _writes = [];
        private readonly Dictionary<string, int> _extensions = [];

        public Func<string, Task>? BeforeWrite { get; set; }
        public Func<string, Task>? BeforeExtension { get; set; }

        public int WritesTo(string key) => _writes.GetValueOrDefault(key);
        public int ExtensionsOf(string key) => _extensions.GetValueOrDefault(key);

        public DistributedCacheEntryOptions? LastOptionsFor(string key) =>
            _options.TryGetValue(key, out var o) ? o : null;

        public byte[]? Get(string key) => _inner.Get(key);
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
            _inner.GetAsync(key, token);

        public void Refresh(string key)
        {
            Count(_extensions, key);
            _inner.Refresh(key);
        }

        public async Task RefreshAsync(string key, CancellationToken token = default)
        {
            if (BeforeExtension is not null) await BeforeExtension(key);
            Count(_extensions, key);
            await _inner.RefreshAsync(key, token);
        }

        public void Remove(string key) => _inner.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) =>
            _inner.RemoveAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            Count(_writes, key);
            _options[key] = options;
            _inner.Set(key, value, options);
        }

        public async Task SetAsync(
            string key, byte[] value, DistributedCacheEntryOptions options,
            CancellationToken token = default)
        {
            if (BeforeWrite is not null) await BeforeWrite(key);
            Count(_writes, key);
            _options[key] = options;
            await _inner.SetAsync(key, value, options, token);
        }

        private static void Count(Dictionary<string, int> counts, string key) =>
            counts[key] = counts.GetValueOrDefault(key) + 1;
    }
}
