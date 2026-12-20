using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting sign-ups that nobody confirmed. The dangerous mistake is deleting somebody who did
/// confirm, or who is signed in, so most of these tests prove what is kept.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class UnconfirmedSignupPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Cutoff = Now.AddDays(-7);

    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<string> _emails = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => e.MailingListId != null && _listIds.Contains(e.MailingListId.Value))
            .ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.EmailLogEntries.Where(e => _emails.Contains(e.Recipient)).ExecuteDeleteAsync();
    }

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private async Task<UnconfirmedSignupPurgeResult> PurgeAsync(DateTime? cutoff = null, int batchSize = 500)
    {
        await using var ctx = fixture.CreateContext();
        return await new UnconfirmedSignupPurgeService(ctx, new FixedClock(Now), batchSize).PurgeAsync(cutoff ?? Cutoff);
    }

    private async Task<Guid> SeedAsync(
        DateTime createdAtUtc, bool signedIn = false, bool confirmed = false, bool suppressed = false,
        string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        email ??= $"purge-{id:N}@example.test";
        _emails.Add(email);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = email,
            Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = signedIn || confirmed ? createdAtUtc : null,
            SuppressedAtUtc = suppressed ? createdAtUtc : null,
            CreatedAtUtc = createdAtUtc
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task SeedTokenAsync(
        Guid subscriberId, DateTime createdAtUtc, string scope = "ConfirmAddress", string? pendingFirstName = null,
        DateTime? expiresAtUtc = null)
    {
        await using var ctx = fixture.CreateContext();
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, TokenHash = Guid.NewGuid().ToString("N"),
            Scope = scope, CreatedAtUtc = createdAtUtc, ExpiresAtUtc = expiresAtUtc ?? createdAtUtc.AddDays(7),
            PendingFirstName = pendingFirstName
        });
        await ctx.SaveChangesAsync();
    }

    private async Task SeedListMembershipAsync(Guid subscriberId)
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"purge-{listId:N}"[..30], Name = "Purge test list", CreatedAtUtc = Now
        });
        await ctx.SaveChangesAsync();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = Now
        });
        await ctx.SaveChangesAsync();
    }

    private async Task SeedEmailLogAsync(
        string recipient, string templateKey = "ListSignupConfirmation", string? clientReference = null)
    {
        await using var ctx = fixture.CreateContext();
        ctx.EmailLogEntries.Add(new EmailLogEntry
        {
            Id = Guid.NewGuid(), CreatedAtUtc = Now.AddDays(-9), Source = "Module",
            TemplateKey = templateKey, Recipient = recipient, Subject = "Confirm", Outcome = "Sent",
            ClientReference = clientReference
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<bool> SubscriberExistsAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.Subscribers.AnyAsync(s => s.Id == id);
    }

    private async Task<int> TokenCountAsync(Guid subscriberId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.CountAsync(t => t.SubscriberId == subscriberId);
    }

    [Fact]
    public async Task AnOldUnconfirmedSignup_IsDeleted_WithItsTokensAndLoggedConfirmationEmail()
    {
        var email = $"purge-old-{Guid.NewGuid():N}@example.test";
        var id = await SeedAsync(Now.AddDays(-9), email: email);
        await SeedTokenAsync(id, Now.AddDays(-9), pendingFirstName: "Pat");
        await SeedEmailLogAsync(email);

        var result = await PurgeAsync();

        Assert.False(await SubscriberExistsAsync(id));
        Assert.Equal(0, await TokenCountAsync(id));
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.EmailLogEntries.AnyAsync(e => e.Recipient == email));
        Assert.Equal(1, result.Subscribers);
        Assert.Equal(1, result.EmailLogRows);
    }

    // Another account can share the mailbox, and the school journeys email the same address. The
    // purge removes the sign-up's confirmation emails only, never that other history.
    [Fact]
    public async Task ThePurge_KeepsEveryOtherEmailLoggedForTheAddress()
    {
        var email = $"purge-shared-{Guid.NewGuid():N}@example.test";
        var id = await SeedAsync(Now.AddDays(-9), email: email);
        await SeedTokenAsync(id, Now.AddDays(-9));
        await SeedEmailLogAsync(email, "PageFollowConfirmation");
        await SeedEmailLogAsync(email, "Generic");
        await SeedEmailLogAsync(email, "PageFollowWelcome");

        var result = await PurgeAsync();

        Assert.False(await SubscriberExistsAsync(id));
        await using var ctx = fixture.CreateContext();
        var left = await ctx.EmailLogEntries.Where(e => e.Recipient == email).Select(e => e.TemplateKey).ToListAsync();
        Assert.Equal(["Generic", "PageFollowWelcome"], left.Order());
        Assert.Equal(1, result.EmailLogRows);
    }

    // A confirmation sent through a published template is logged under the generic key, with the
    // confirmation's own client reference. It is still the sign-up's confirmation, so it goes.
    [Theory]
    [InlineData("list-signup-confirmation")]
    [InlineData("page-follow-confirmation")]
    public async Task AConfirmationSentThroughAPublishedTemplate_IsPurged(string clientReference)
    {
        var email = $"purge-generic-{Guid.NewGuid():N}@example.test";
        var id = await SeedAsync(Now.AddDays(-9), email: email);
        await SeedTokenAsync(id, Now.AddDays(-9));
        await SeedEmailLogAsync(email, "Generic", clientReference);
        await SeedEmailLogAsync(email, "Generic", Guid.NewGuid().ToString());

        var result = await PurgeAsync();

        await using var ctx = fixture.CreateContext();
        var left = await ctx.EmailLogEntries.Where(e => e.Recipient == email).Select(e => e.ClientReference).ToListAsync();
        Assert.DoesNotContain(clientReference, left);
        Assert.Single(left);
        Assert.Equal(1, result.EmailLogRows);
    }

    [Fact]
    public async Task ARecentUnconfirmedSignup_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-2));
        await SeedTokenAsync(id, Now.AddDays(-2));

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
        Assert.Equal(1, await TokenCountAsync(id));
    }

    [Fact]
    public async Task AnOldSignupThatAskedAgainRecently_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-30));
        await SeedTokenAsync(id, Now.AddDays(-30));
        await SeedTokenAsync(id, Now.AddDays(-1));

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
        // The earlier, unused request goes; the recent one stays.
        Assert.Equal(1, await TokenCountAsync(id));
    }

    [Fact]
    public async Task AConfirmedAnonymousSubscriber_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-30), confirmed: true);

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
    }

    [Fact]
    public async Task ASignedInSubscriber_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-30), signedIn: true);

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
    }

    [Fact]
    public async Task ASuppressedAddress_IsKept_SoTheBlockSurvives()
    {
        var id = await SeedAsync(Now.AddDays(-30), suppressed: true);

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
    }

    [Fact]
    public async Task AnAnonymousSubscriberWithAConfirmedMembership_IsKept()
    {
        // Unconfirmed on the row, yet a list membership exists: whatever the cause, never delete it.
        var id = await SeedAsync(Now.AddDays(-30));
        await SeedListMembershipAsync(id);

        await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
    }

    // The wait setting can be shorter than the link lifetime. A link somebody can still click must
    // not lose its sign-up.
    [Fact]
    public async Task AnOldSignupWhoseConfirmationLinkIsStillLive_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-9));
        await SeedTokenAsync(id, Now.AddDays(-9), expiresAtUtc: Now.AddDays(3));

        var result = await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
        Assert.Equal(0, result.Subscribers);
        Assert.Equal(1, await TokenCountAsync(id));
    }

    [Fact]
    public async Task AnOldPendingRequestWhoseLinkIsStillLive_IsKept()
    {
        var id = await SeedAsync(Now.AddDays(-60), confirmed: true);
        await SeedTokenAsync(id, Now.AddDays(-30), pendingFirstName: "Pat", expiresAtUtc: Now.AddDays(1));

        var result = await PurgeAsync();

        Assert.Equal(0, result.PendingRequests);
        Assert.Equal(1, await TokenCountAsync(id));
    }

    [Fact]
    public async Task ABacklogLargerThanOneBatch_IsDeletedInBatches()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(await SeedAsync(Now.AddDays(-9)));

        var result = await PurgeAsync(batchSize: 2);

        Assert.Equal(5, result.Subscribers);
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.Subscribers.AnyAsync(s => ids.Contains(s.Id)));
    }

    [Fact]
    public async Task AnOldPendingRequestFromAConfirmedSubscriber_IsDeleted_AndTheSubscriberKept()
    {
        var id = await SeedAsync(Now.AddDays(-60), confirmed: true);
        await SeedTokenAsync(id, Now.AddDays(-30), pendingFirstName: "Pat");
        await SeedTokenAsync(id, Now.AddDays(-30), scope: "UnsubscribeAll");
        await SeedTokenAsync(id, Now.AddDays(-1), pendingFirstName: "Sam");

        var result = await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
        Assert.Equal(2, await TokenCountAsync(id));
        Assert.Equal(1, result.PendingRequests);
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.SubscriberTokens.AnyAsync(t => t.SubscriberId == id && t.PendingFirstName == "Pat"));
    }

    [Fact]
    public async Task Purge_DeletesExpiredUnusedConfirmTokens_OnSignedInSubscribers()
    {
        var id = await SeedAsync(Now.AddDays(-60), signedIn: true);
        await SeedTokenAsync(id, Now.AddDays(-30), pendingFirstName: "Pat");
        await SeedTokenAsync(id, Now.AddDays(-1), pendingFirstName: "Sam");

        var result = await PurgeAsync();

        Assert.True(await SubscriberExistsAsync(id));
        Assert.Equal(1, await TokenCountAsync(id));
        Assert.Equal(1, result.PendingRequests);
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.SubscriberTokens.AnyAsync(t => t.SubscriberId == id && t.PendingFirstName == "Pat"));
    }

    // The purge selects, then deletes. Someone who confirms in between must survive.
    [Fact]
    public async Task Purge_KeepsASubscriberWhoConfirmsBetweenTheSelectAndTheDelete()
    {
        var email = $"purge-race-{Guid.NewGuid():N}@example.test";
        var id = await SeedAsync(Now.AddDays(-9), email: email);
        await SeedTokenAsync(id, Now.AddDays(-9));
        await SeedEmailLogAsync(email);
        var interceptor = new ConfirmBeforeDeleteInterceptor(fixture, id);

        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            await new UnconfirmedSignupPurgeService(ctx).PurgeAsync(Cutoff);
        }

        Assert.True(interceptor.Fired);
        Assert.True(await SubscriberExistsAsync(id));
        await using var verify = fixture.CreateContext();
        Assert.True(await verify.EmailLogEntries.AnyAsync(e => e.Recipient == email));
    }

    // The purge selects, then deletes. Someone who asks again in between must survive, with the
    // fresh link they were just sent.
    [Fact]
    public async Task Purge_KeepsASubscriberWhoAsksAgainBetweenTheSelectAndTheDelete()
    {
        var id = await SeedAsync(Now.AddDays(-9));
        await SeedTokenAsync(id, Now.AddDays(-9));
        var interceptor = new BeforeSubscriberDeleteInterceptor(() => SeedTokenAsync(id, Now));

        await using (var ctx = fixture.CreateRetryingContext(interceptor))
        {
            await new UnconfirmedSignupPurgeService(ctx).PurgeAsync(Cutoff);
        }

        Assert.True(interceptor.Fired);
        Assert.True(await SubscriberExistsAsync(id));
        // The old link goes with the stale pending requests; the fresh one stays.
        Assert.Equal(1, await TokenCountAsync(id));
    }

    private sealed class ConfirmBeforeDeleteInterceptor(PostgresFixture fixture, Guid subscriberId)
        : DbCommandInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Fired && command.CommandText.Replace("\"", "").Contains("DELETE FROM subscribers", StringComparison.Ordinal))
            {
                Fired = true;
                await using var other = fixture.CreateContext();
                await other.Subscribers.Where(s => s.Id == subscriberId)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.ConfirmedAtUtc, DateTime.UtcNow), cancellationToken);
            }
            return result;
        }
    }

    private sealed class BeforeSubscriberDeleteInterceptor(Func<Task> act) : DbCommandInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Fired && command.CommandText.Replace("\"", "").Contains("DELETE FROM subscribers", StringComparison.Ordinal))
            {
                Fired = true;
                await act();
            }
            return result;
        }
    }

    [Fact]
    public async Task AnEarlierCutoff_KeepsWhatAShorterWaitWouldDelete()
    {
        var id = await SeedAsync(Now.AddDays(-20));

        await PurgeAsync(Now.AddDays(-30));
        Assert.True(await SubscriberExistsAsync(id));

        await PurgeAsync(Now.AddDays(-10));
        Assert.False(await SubscriberExistsAsync(id));
    }
}
