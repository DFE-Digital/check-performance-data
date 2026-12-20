using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Double opt-in for the one unauthenticated endpoint that causes outbound mail. The properties
/// pinned here are the ones that stop it being abused: nothing joins a list before the emailed link
/// is clicked, the response never reveals whether an address is known, and the same address cannot
/// be mailed repeatedly.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class OpenSignupServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _listId = Guid.NewGuid();
    private readonly Guid _otherListId = Guid.NewGuid();
    private readonly List<string> _addresses = [];
    private string _listKey = string.Empty;
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();

    public async Task InitializeAsync()
    {
        _listKey = $"open-{_listId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "KS4 updates",
            IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId || l.Id == _otherListId).ExecuteDeleteAsync();
    }

    private string NewAddress()
    {
        var address = $"open-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return address;
    }

    private OpenSignupService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        NotificationAbuseSettings? abuse = null,
        ISignupConfirmationQueue? queue = null,
        ILogger<OpenSignupService>? logger = null,
        FakeSourceCheck? sourceCheck = null,
        IRateLimiter? limiter = null) =>
        new(ctx,
            new SubscriberTokenService(ctx, new Fixtures.StubSettingService()),
            queue ?? new ImmediateSignupConfirmationQueue(_mailer),
            limiter ?? TestRateLimiter.For(ctx), sourceCheck ?? new FakeSourceCheck(),
            Options.Create(abuse ?? new NotificationAbuseSettings()),
            logger ?? NullLogger<OpenSignupService>.Instance,
            NoRules.Service());

    private static string CapturedUrl(INotificationMailer mailer)
    {
        var call = mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendListConfirmationAsync));
        return (string)call.GetArguments()[2]!;
    }

    // Every request in this class draws on one per-client sign-up budget in a shared database, so a
    // literal key shared across tests would let whichever ran first exhaust it for the rest. Tests
    // that exercise the limit itself pick their own key deliberately.
    private static string NewClient() => $"client-{Guid.NewGuid():N}";

    private static string TokenFrom(string confirmUrl) => confirmUrl.Split('/').Last();

    // A repeat request sends nothing while a link is live, so a second live link for the same address
    // and list comes from the path an admin resend uses.
    private async Task<string> MintSecondLinkAsync(string address, Guid listId)
    {
        await using var ctx = fixture.CreateContext();
        var subscriberId = (await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;
        return await ConfirmAddressToken.MintAsync(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), DateTime.UtcNow, TimeSpan.FromDays(7), subscriberId, listId, null,
            SubscriberNames.None, CancellationToken.None);
    }

    // The link records the address its email goes to, not whatever the row says when it is made.
    // A row that moves between the request's read and its lock would otherwise stamp the new
    // address on a link mailed to the old one, and the old mailbox could confirm the moved row.
    [Fact]
    public async Task AConfirmLink_RecordsTheAddressItIsMailedTo_NotTheRowsCurrentOne()
    {
        var mailed = NewAddress();
        await using (var request = fixture.CreateContext())
        {
            await Sut(request).RequestAsync(mailed, _listKey, NewClient());
        }
        var movedTo = NewAddress();
        await using (var move = fixture.CreateContext())
        {
            await move.Subscribers.Where(s => s.EmailNormalised == mailed)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, movedTo));
        }

        await using var ctx = fixture.CreateContext();
        var subscriberId = (await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == movedTo)).Id;
        var token = await ConfirmAddressToken.MintAsync(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), DateTime.UtcNow, TimeSpan.FromDays(7),
            subscriberId, _listId, null, SubscriberNames.None, CancellationToken.None, emailNormalised: mailed);

        var hash = SubscriberTokenService.HashForLookup(token);
        Assert.Equal(mailed, await ctx.SubscriberTokens.Where(t => t.TokenHash == hash).Select(t => t.EmailNormalised).SingleAsync());
    }

    // ── Nothing joins before the link is clicked ────────────────────────────

    [Fact]
    public async Task Request_QueuesTheEmailWithTheHashOfItsOwnLiveToken()
    {
        // The send-time gate finds the link by this hash, so it must be the hash of the token in the
        // link, and the real gate must accept the email it was queued with.
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx, queue: queue).RequestAsync(address, _listKey, NewClient());

        var queued = Assert.Single(queue.Queued);
        Assert.Equal(SubscriberTokenService.HashForLookup(queued.ConfirmUrl.Split('/').Last()), queued.TokenHash);
        Assert.True(await new SignupConfirmationGate(ctx).IsStillWantedAsync(queued, CancellationToken.None));
    }

    [Fact]
    public async Task Request_CreatesAnUnconfirmedSubscriber_AndJoinsNothingYet()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.UserSub);
        Assert.Equal("Anonymous", subscriber.Origin);
        // Unconfirmed: nothing may email this row until the link is clicked.
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task Request_WhenAnotherRequestCreatesTheSameAddressFirst_UsesThatRow()
    {
        var address = NewAddress();
        var race = new RacingSubscriberInsert(fixture.ConnectionString);
        await using var ctx = fixture.CreateRetryingContext(race);

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        await using var verify = fixture.CreateContext();
        var only = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Equal(race.RacedId, only.Id);
        Assert.True(await verify.SubscriberTokens.AnyAsync(t => t.SubscriberId == only.Id));
    }

    [Fact]
    public async Task Confirm_JoinsTheList_AndMarksTheAddressConfirmed()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());

        var outcome = await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        Assert.Equal("KS4 updates", outcome.List!.Name);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.NotNull(subscriber.ConfirmedAtUtc);
        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    // A link is bound to the address it was minted for. If the row moves to another address
    // between the request and the click, the old mailbox's link must not join anything on the
    // moved row.
    [Fact]
    public async Task Confirm_ForALinkMintedBeforeTheRowMoved_IsInvalid_AndJoinsNothing()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var url = CapturedUrl(_mailer);
        var movedTo = NewAddress();
        await using (var move = fixture.CreateContext())
        {
            await move.Subscribers.Where(s => s.EmailNormalised == address)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, movedTo));
        }

        await using var confirm = fixture.CreateContext();
        var outcome = await Sut(confirm).ConfirmAsync(TokenFrom(url), null, null);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == movedTo);
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
        Assert.Null(subscriber.ConfirmedAtUtc);
    }

    // A confirm waits on the subscriber row (a sign-in update, say). Whatever happens to the link
    // in the meantime is read again under the lock: past its expiry or purged, it is the invalid
    // page, never a membership after the deadline and never a 500.
    private async Task<ConfirmWhileResult> ConfirmWhileTheLinkChangesAsync(Func<Guid, string, Task> changeLink)
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var url = CapturedUrl(_mailer);
        var subscriberId = (await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;

        await using var holder = fixture.CreateContext();
        await using var tx = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM subscribers WHERE id = {subscriberId} FOR UPDATE");

        await using var waiting = fixture.CreateContext();
        var confirm = Task.Run(() => Sut(waiting).ConfirmAsync(TokenFrom(url), null, null));
        await Task.Delay(1500);
        Assert.False(confirm.IsCompleted);

        await changeLink(subscriberId, TokenFrom(url));
        await tx.CommitAsync();
        return new ConfirmWhileResult(await confirm, subscriberId);
    }

    private sealed record ConfirmWhileResult(ConfirmSignupOutcome Outcome, Guid SubscriberId);

    [Fact]
    public async Task Confirm_ThatWaitsPastTheLinksExpiry_IsInvalid_AndJoinsNothing()
    {
        var result = await ConfirmWhileTheLinkChangesAsync(async (subscriberId, token) =>
        {
            var hash = SubscriberTokenService.HashForLookup(token);
            await using var other = fixture.CreateContext();
            await other.SubscriberTokens.Where(t => t.TokenHash == hash)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        });

        Assert.Equal(ConfirmSignupResult.LinkInvalid, result.Outcome.Result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == result.SubscriberId));
    }

    [Fact]
    public async Task Confirm_ThatWaitsWhileTheLinkIsPurged_IsInvalid_NotAnError()
    {
        var result = await ConfirmWhileTheLinkChangesAsync(async (subscriberId, token) =>
        {
            var hash = SubscriberTokenService.HashForLookup(token);
            await using var other = fixture.CreateContext();
            await other.SubscriberTokens.Where(t => t.TokenHash == hash).ExecuteDeleteAsync();
        });

        Assert.Equal(ConfirmSignupResult.LinkInvalid, result.Outcome.Result);
    }

    // Two requests for one address at the same moment. Each used to find no live link and mail
    // the inbox; now they take turns on the subscriber row, so the second finds the first's link.
    [Fact]
    public async Task TwoRequestsAtOnce_ForOneAddress_SendOneEmail()
    {
        var address = NewAddress();
        await using (var first = fixture.CreateContext())
        {
            // The row exists already, so the race is over the link and not over creating the row.
            await Sut(first).RequestAsync(address, _listKey, NewClient());
        }
        _mailer.ClearReceivedCalls();
        await using (var expire = fixture.CreateContext())
        {
            await expire.SubscriberTokens.Where(t => t.Subscriber!.EmailNormalised == address)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow));
        }

        async Task RequestOnceAsync()
        {
            await using var ctx = fixture.CreateContext();
            await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        }
        await Task.WhenAll(RequestOnceAsync(), RequestOnceAsync(), RequestOnceAsync());

        Assert.Equal(1, _mailer.ReceivedCalls().Count(
            c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendListConfirmationAsync)));
    }

    private async Task<Guid> SeedSignedInRowAsync(string address)
    {
        var id = Guid.NewGuid();
        await using var seed = fixture.CreateContext();
        seed.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = address, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await seed.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Confirm_WhenSeveralAccountsShareTheAddress_JoinsTheAnonymousRow_NotAnArbitraryAccount()
    {
        var address = NewAddress();
        var first = await SeedSignedInRowAsync(address);
        var second = await SeedSignedInRowAsync(address);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.RequestAsync(address, _listKey, NewClient());
        var outcome = await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        var member = await ctx.ListSubscriptions.AsNoTracking().SingleAsync(s => s.MailingListId == _listId
            && ctx.Subscribers.Any(x => x.Id == s.SubscriberId && x.EmailNormalised == address));
        Assert.NotEqual(first, member.SubscriberId);
        Assert.NotEqual(second, member.SubscriberId);
        var row = await ctx.Subscribers.AsNoTracking().SingleAsync(s => s.Id == member.SubscriberId);
        Assert.Null(row.UserSub);
    }

    [Fact]
    public async Task Confirm_WhenExactlyOneAccountHoldsTheAddress_JoinsThatAccount()
    {
        var address = NewAddress();
        var only = await SeedSignedInRowAsync(address);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.RequestAsync(address, _listKey, NewClient());
        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == only && s.MailingListId == _listId));
    }

    // A confirm that read the list just before an admin deleted or closed it must not commit a
    // membership after that change. The link stays unspent, as for a list that was already closed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Confirm_RacingAListDeleteOrClose_DoesNotJoin(bool delete)
    {
        var address = NewAddress();
        await using (var request = fixture.CreateContext())
        {
            await Sut(request).RequestAsync(address, _listKey, NewClient());
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using var change = delete
            ? await UncommittedChange.DeleteAsync(fixture.ConnectionString, _listId)
            : await UncommittedChange.CloseAsync(fixture.ConnectionString, _listId);
        await using var ctx = fixture.CreateContext();

        var outcome = await change.CommitWhileRunningAsync(() => Sut(ctx).ConfirmAsync(token, null, null));

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.IgnoreQueryFilters().AnyAsync(s => s.MailingListId == _listId));
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.ConfirmedAtUtc);
    }

    // An unsubscribe revokes the address's live confirm links. A confirm that read its link just
    // before must not then spend it and join: it waits for the revoke and sees it.
    [Fact]
    public async Task Confirm_RacingAnUnsubscribeThatRevokesTheLink_DoesNotJoin()
    {
        var address = NewAddress();
        await using (var request = fixture.CreateContext())
        {
            await Sut(request).RequestAsync(address, _listKey, NewClient());
        }
        var token = TokenFrom(CapturedUrl(_mailer));
        Guid subscriberId;
        await using (var read = fixture.CreateContext())
        {
            subscriberId = (await read.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;
        }

        await using var revoke = await UncommittedChange.RevokeConfirmLinksAsync(fixture.ConnectionString, subscriberId);
        await using var ctx = fixture.CreateContext();

        var outcome = await revoke.CommitWhileRunningAsync(() => Sut(ctx).ConfirmAsync(token, null, null));

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriberId));
    }

    // An admin saves "collect no names" while a confirm waits on the list lock. The names typed on
    // the confirm page are checked against the setting under the lock, so none are stored.
    [Fact]
    public async Task Confirm_WhenTheNameSettingChangesWhileItWaits_StoresNoNames()
    {
        await using (var setup = fixture.CreateContext())
        {
            await setup.MailingLists.Where(l => l.Id == _listId)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.NameCollection, NameCollection.Optional));
        }
        var address = NewAddress();
        await using (var request = fixture.CreateContext())
        {
            await Sut(request).RequestAsync(address, _listKey, NewClient());
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using var change = await UncommittedChange.SetNameCollectionAsync(fixture.ConnectionString, _listId, "None");
        await using var ctx = fixture.CreateContext();

        var outcome = await change.CommitWhileRunningAsync(() => Sut(ctx).ConfirmAsync(token, "Ada", "Lovelace"));

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        await using var verify = fixture.CreateContext();
        var subscriberId = (await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;
        var row = await verify.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriberId);
        Assert.Null(row.FirstName);
        Assert.Null(row.LastName);
    }

    [Fact]
    public async Task Request_ThenConfirm_StoresTheSourcePageOnTheMembership()
    {
        var address = NewAddress();
        var page = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: page);

        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var row = await ctx.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Equal(page, row.SourcePageNodeId);
    }

    [Fact]
    public async Task Request_Twice_WithALiveLink_KeepsTheFirstSourcePage()
    {
        var address = NewAddress();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: first);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: second);

        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var row = await ctx.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Equal(first, row.SourcePageNodeId);
    }

    // A confirmation that may have gone is recorded as not sent, and the link is not revoked. A
    // repeat request sends a second email, and the first link must still do its job.
    [Fact]
    public async Task Request_Again_AfterAFailedSend_LeavesTheFirstLinkConfirmable()
    {
        var address = NewAddress();
        var page = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: page);
        var firstUrl = CapturedUrl(_mailer);
        await ctx.SubscriberTokens
            .Where(t => t.Subscriber!.EmailNormalised == address)
            .ExecuteUpdateAsync(set => set
                .SetProperty(t => t.EmailedAtUtc, (DateTime?)null)
                .SetProperty(t => t.EmailFailedAtUtc, DateTime.UtcNow));
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: page);
        Assert.NotEqual(firstUrl, CapturedUrl(_mailer));

        var outcome = await sut.ConfirmAsync(TokenFrom(firstUrl), null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var row = await ctx.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Equal(page, row.SourcePageNodeId);
    }

    // The page an earlier link came from stopped offering the list. That link cannot be confirmed,
    // so it is not a live link, and a request through a page that still offers the list gets an email.
    [Fact]
    public async Task Request_ThroughAnotherPage_WhenTheFirstPageNoLongerOffersTheList_SendsAnEmail()
    {
        var address = NewAddress();
        var pageA = Guid.NewGuid();
        var pageB = Guid.NewGuid();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: pageA);
        sourceCheck.ClosedSources.Add(pageA);

        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: pageB);

        Assert.Equal(2, _mailer.ReceivedCalls().Count(
            c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendListConfirmationAsync)));
    }

    [Fact]
    public async Task Confirm_ClearsThePendingSourcePage()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: Guid.NewGuid());

        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = await ctx.SubscriberTokens.Where(t => t.SubscriberId == subscriber.Id).ToListAsync();
        Assert.NotEmpty(tokens);
        Assert.All(tokens, t => Assert.Null(t.PendingSourcePageNodeId));
    }

    [Fact]
    public async Task Confirm_IsSingleUse()
    {
        // Unlike an unsubscribe token. This one grants joining something, so a replayed link is
        // worth having; an unsubscribe link only ever takes away.
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var token = TokenFrom(CapturedUrl(_mailer));

        Assert.Equal(ConfirmSignupResult.Confirmed, (await sut.ConfirmAsync(token, null, null)).Result);
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(token, null, null)).Result);
    }

    [Fact]
    public async Task Confirm_SubmittedTwiceAtOnce_BothReportConfirmed_ButOnlyOneMembershipRow()
    {
        // A double click, or a browser retrying a slow response, can fire the same POST twice
        // before either has committed. Both read the token as still live and the membership as not
        // yet existing; only one insert can win the unique index.
        var address = NewAddress();
        await using var seed = fixture.CreateContext();
        var seedSut = Sut(seed);
        await seedSut.RequestAsync(address, _listKey, NewClient());
        var token = TokenFrom(CapturedUrl(_mailer));
        var subscriberId = (await seed.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;

        var (outcomeA, outcomeB) = await ConfirmAtTheSameTimeAsync(subscriberId, token, token);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcomeA.Result);
        Assert.Equal(ConfirmSignupResult.Confirmed, outcomeB.Result);

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.ListSubscriptions.CountAsync(s => s.SubscriberId == subscriberId));
        Assert.All(
            await verify.SubscriberTokens
                .Where(t => t.SubscriberId == subscriberId && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress))
                .ToListAsync(),
            t => Assert.NotNull(t.UsedAtUtc));
    }

    [Fact]
    public async Task Confirm_TwoDifferentLinksSubmittedAtOnce_BothReportConfirmed_ButOnlyOneMembershipRow()
    {
        // An admin resend gives one address a second live link. A person who opens both at once makes
        // two confirmations with different tokens: neither can fail, and only one membership row can
        // exist.
        var address = NewAddress();
        await using var seed = fixture.CreateContext();
        var seedSut = Sut(seed);
        await seedSut.RequestAsync(address, _listKey, NewClient());
        var tokenA = TokenFrom(CapturedUrl(_mailer));
        var tokenB = await MintSecondLinkAsync(address, _listId);
        Assert.NotEqual(tokenA, tokenB);
        var subscriberId = (await seed.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;

        var (outcomeA, outcomeB) = await ConfirmAtTheSameTimeAsync(subscriberId, tokenA, tokenB);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcomeA.Result);
        Assert.Equal(ConfirmSignupResult.Confirmed, outcomeB.Result);

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.ListSubscriptions.CountAsync(s => s.SubscriberId == subscriberId));
        // The link that won is used up. The other stays live until it is used or expires, which is
        // how an older link behaves on purpose, so only one used link is required here.
        Assert.Contains(
            await verify.SubscriberTokens
                .Where(t => t.SubscriberId == subscriberId && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress))
                .ToListAsync(),
            t => t.UsedAtUtc != null);
    }

    private async Task<(ConfirmSignupOutcome A, ConfirmSignupOutcome B)> ConfirmAtTheSameTimeAsync(
        Guid subscriberId, string tokenA, string tokenB)
    {
        // Holding FOR UPDATE on the subscriber row forces both calls' SaveChangesAsync to queue
        // behind this connection before either commits — the membership insert's foreign-key check
        // needs a share lock on the same row — proven by polling for two blocked backends, not
        // assumed from a fixed delay.
        await using var lockConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await lockConnection.OpenAsync();
        await using var lockTx = await lockConnection.BeginTransactionAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT id FROM subscribers WHERE id = @id FOR UPDATE", lockConnection, lockTx))
        {
            lockCommand.Parameters.AddWithValue("id", subscriberId);
            await using var reader = await lockCommand.ExecuteReaderAsync();
        }

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        var taskA = Sut(ctxA).ConfirmAsync(tokenA, null, null);
        var taskB = Sut(ctxB).ConfirmAsync(tokenB, null, null);

        // Whatever happens below, the lock must be released and both calls drained before ctxA/ctxB
        // are disposed — disposing a context while its own in-flight query is still blocked on this
        // connection's lock corrupts the connection rather than reporting a clean assertion failure.
        try
        {
            await WaitUntilBlockedAsync(expectedWaiters: 2);
        }
        finally
        {
            await lockTx.CommitAsync();

            // Drained here, not just below, so a failed wait still lets both calls finish before
            // the contexts are disposed; WhenAny observes completion without rethrowing, leaving
            // the wait's own exception as the one reported.
            await Task.WhenAll(Task.WhenAny(taskA), Task.WhenAny(taskB))
                .WaitAsync(TimeSpan.FromSeconds(30));
        }

        var outcomeA = await taskA;
        var outcomeB = await taskB;


        return (outcomeA, outcomeB);
    }

    // Counts every blocked backend in this database, whichever statement each is on and whoever it
    // waits for: the first call to reach the held row waits on this test's lock, and the second
    // can instead queue behind the first's uncommitted membership insert — both still blocked
    // before either has committed, which is the state this needs.
    private async Task WaitUntilBlockedAsync(int expectedWaiters)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity " +
                "WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0",
                pollConnection);
            var waiting = (long)(await poll.ExecuteScalarAsync())!;
            if (waiting >= expectedWaiters) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        await using var dumpConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await dumpConnection.OpenAsync();
        await using var dump = new Npgsql.NpgsqlCommand(
            "SELECT pid, state, wait_event_type, wait_event, query FROM pg_stat_activity WHERE datname = current_database()",
            dumpConnection);
        await using var reader = await dump.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add($"pid={reader.GetInt32(0)} state={reader.GetString(1)} " +
                $"wait_event_type={(reader.IsDBNull(2) ? "-" : reader.GetString(2))} " +
                $"wait_event={(reader.IsDBNull(3) ? "-" : reader.GetString(3))} " +
                $"query={(reader.IsDBNull(4) ? "-" : reader.GetString(4))}");
        }
        Assert.Fail($"Timed out waiting for {expectedWaiters} blocked backend(s):\n" +
            string.Join('\n', rows));
    }

    [Fact]
    public async Task Request_TwiceForTheSameListAndAddress_ClearsTheEarlierTokensParkedName()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.RequestAsync(address, _listKey, NewClient(), new SubscriberNames("Rude", "Name"));
        var firstToken = TokenFrom(CapturedUrl(_mailer));

        await sut.RequestAsync(address, _listKey, NewClient(), null);

        var firstPreview = await Sut(ctx).PreviewConfirmAsync(firstToken);
        Assert.NotNull(firstPreview);
        Assert.Null(firstPreview!.FirstName);
        Assert.Null(firstPreview.LastName);
    }

    [Fact]
    public async Task Confirm_RejectsAnExpiredToken()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings
        {
            ConfirmationLifetime = TimeSpan.FromMilliseconds(-1)
        });
        await sut.RequestAsync(address, _listKey, NewClient());

        Assert.Equal(
            ConfirmSignupResult.LinkInvalid,
            (await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null)).Result);
    }

    [Fact]
    public async Task Confirm_RejectsAnUnsubscribeTokenReplayedAtThisEndpoint()
    {
        // Scope is checked on redemption, so a token minted for one purpose cannot be used for
        // another — here, turning a link that only ever removes things into one that adds one.
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);

        var unsubscribeToken = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService())
            .MintAsync(subscriber.Id, SubscriberTokenScope.UnsubscribeAll);

        Assert.Equal(
            ConfirmSignupResult.LinkInvalid,
            (await sut.ConfirmAsync(unsubscribeToken, null, null)).Result);
    }

    [Fact]
    public async Task PreviewConfirmAsync_ReturnsThePendingNames_WithoutConsumingTheToken()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(
                address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using var ctx2 = fixture.CreateContext();
        var preview = await Sut(ctx2).PreviewConfirmAsync(token);

        Assert.NotNull(preview);
        Assert.Equal("KS4 updates", preview!.ListName);
        Assert.Equal("Zebedee", preview.FirstName);
        Assert.Equal("Quennell", preview.LastName);

        // Looking, not clicking: the token is still unused and the subscriber is still unconfirmed.
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.ConfirmedAtUtc);
        var tokenRow = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id);
        Assert.Null(tokenRow.UsedAtUtc);
    }

    [Fact]
    public async Task PreviewConfirmAsync_ShowsNoParkedNames_WhenTheListNoLongerAsksForThem()
    {
        // The names were parked while the list asked for them. An admin then set the list to
        // collect no names. The confirm page must not show the parked names again, because the
        // confirm step would discard them anyway.
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(
                address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));
        }
        var token = TokenFrom(CapturedUrl(_mailer));
        await SetNameCollectionAsync(NameCollection.None);

        await using var ctx2 = fixture.CreateContext();
        var preview = await Sut(ctx2).PreviewConfirmAsync(token);

        Assert.NotNull(preview);
        Assert.Equal(NameCollection.None, preview!.NameCollection);
        Assert.Null(preview.FirstName);
        Assert.Null(preview.LastName);
    }

    [Fact]
    public async Task PreviewConfirmAsync_ReturnsNull_ForAnUnknownToken()
    {
        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).PreviewConfirmAsync("not-a-real-token"));
    }

    [Fact]
    public async Task Confirm_StoresTheNamesAsSubmitted_NotWhateverWasParked()
    {
        // Models what the confirm page actually does: it prefills from the parked name, but the
        // owner can change it before the POST, and it is the POST's values that get stored.
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(
                address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ConfirmAsync(token, "Florence", "Nightingale");
            Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var membership = await verify.ListSubscriptions.SingleAsync(m => m.SubscriberId == subscriber.Id);
        Assert.Equal("Florence", membership.FirstName);
        Assert.Equal("Nightingale", membership.LastName);
    }

    [Fact]
    public async Task Confirm_WithNamesCleared_StoresNoNames()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(
                address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ConfirmAsync(token, null, null);
            Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var membership = await verify.ListSubscriptions.SingleAsync(m => m.SubscriberId == subscriber.Id);
        Assert.Null(membership.FirstName);
        Assert.Null(membership.LastName);
    }

    [Fact]
    public async Task Confirm_WithAnInvalidName_RefusesAndLeavesTheTokenLive()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(address, _listKey, Guid.NewGuid().ToString("N"));
        }
        var token = TokenFrom(CapturedUrl(_mailer));

        await using (var ctx = fixture.CreateContext())
        {
            var outcome = await Sut(ctx).ConfirmAsync(token, "<script>", null);
            Assert.Equal(ConfirmSignupResult.InvalidName, outcome.Result);
            Assert.Contains(outcome.NameErrors, e => e.Field == "FirstName");
        }

        // The token was not consumed by the refused attempt, so a corrected resubmission still works.
        await using var retry = fixture.CreateContext();
        var again = await Sut(retry).ConfirmAsync(token, "Florence", null);
        Assert.Equal(ConfirmSignupResult.Confirmed, again.Result);
    }

    // ── The response never reveals whether an address is known ──────────────

    [Fact]
    public async Task Request_ForANewAddress_ReturnsWithoutWaitingForTheEmailToBeSent()
    {
        // A known address returns at once, because nothing is sent to it. If a new address waited
        // for GOV.UK Notify, the response time would show which addresses the service knows.
        var address = NewAddress();
        var neverSent = new TaskCompletionSource<DirectSendResult>();
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(neverSent.Task);
        await using var ctx = fixture.CreateContext();

        var request = Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var finished = await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(request, finished);
        Assert.Equal(OpenSignupOutcome.Accepted, await request);
        await using var verify = fixture.CreateContext();
        Assert.True(await verify.SubscriberTokens.AnyAsync(
            t => t.Subscriber.EmailNormalised == address && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress)));
    }

    [Fact]
    public async Task Request_QueuesTheConfirmation_WithARelativeLinkAndNoAddressInTheLogTarget()
    {
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx, queue: queue).RequestAsync(address, _listKey, NewClient());

        var queued = Assert.Single(queue.Queued);
        Assert.Equal(SignupConfirmationKind.List, queued.Kind);
        Assert.Equal(address, queued.Email);
        Assert.Equal("KS4 updates", queued.Title);
        Assert.StartsWith("/notifications/confirm/", queued.ConfirmUrl);
        Assert.DoesNotContain(address, queued.Target);
        Assert.DoesNotContain(address, queued.ToString());
        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(TokenFrom(queued.ConfirmUrl)));
    }

    [Fact]
    public async Task Request_WhenTheQueueIsFull_IsStillAccepted_AndRevokesTheUnsentLink()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx, queue: new ImmediateSignupConfirmationQueue(_mailer, accept: false))
            .RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        var link = await verify.SubscriberTokens.SingleAsync(
            t => t.Subscriber.EmailNormalised == address && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress));
        Assert.NotNull(link.RevokedAtUtc);
    }

    [Fact]
    public async Task Request_WhenTheQueueIsFull_LogsAWarningWithoutTheAddress()
    {
        var address = NewAddress();
        var logger = new WarningLogger();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx, queue: new ImmediateSignupConfirmationQueue(_mailer, accept: false), logger: logger)
            .RequestAsync(address, _listKey, NewClient());

        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("Could not queue a sign-up confirmation", warning);
        Assert.DoesNotContain(address, warning, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class WarningLogger : ILogger<OpenSignupService>
    {
        public List<string> Warnings { get; } = [];

        public List<string?> WarningEventNames { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning) return;
            Warnings.Add(formatter(state, exception));
            WarningEventNames.Add(eventId.Name);
        }
    }

    [Fact]
    public async Task Request_ForAnAddressAlreadyConfirmedOnTheList_QueuesNothing()
    {
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, queue: queue);
        await sut.RequestAsync(address, _listKey, NewClient());
        await sut.ConfirmAsync(TokenFrom(queue.Queued[0].ConfirmUrl), null, null);

        await sut.RequestAsync(address, _listKey, NewClient());

        Assert.Single(queue.Queued);
    }


    [Fact]
    public async Task Request_ForAnAddressAlreadyConfirmedOnTheList_SendsNothing_ButStillReportsAccepted()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);
        _mailer.ClearReceivedCalls();

        var outcome = await sut.RequestAsync(address, _listKey, NewClient());

        // Same answer the caller gets for a brand-new address...
        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        // ...but no second email, so the form cannot be used to mail somebody repeatedly.
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task Request_ForASuppressedAddress_SendsNoConfirmation_ButIsAccepted()
    {
        var address = NewAddress();
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = null, EmailNormalised = address, Origin = "Anonymous",
                CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
                SuppressionReason = "permanent-failure"
            });
            await seedCtx.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(
            t => t.Subscriber.EmailNormalised == address));
    }

    [Fact]
    public async Task Request_ForAManuallyTurnedOffAddress_SendsNothing_AndLooksAccepted()
    {
        // An administrator turning an address off must hold against the open form too: the visitor
        // gets the same answer as anyone else, but no email goes out and no token is written.
        var address = NewAddress();
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = null, EmailNormalised = address, Origin = "Anonymous",
                CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
                SuppressionReason = SuppressionReasons.Manual
            });
            await seedCtx.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => t.Subscriber.EmailNormalised == address));
    }

    [Fact]
    public async Task Request_ForAnAddressSuppressedOnlyOnAnotherRow_SendsNoConfirmation()
    {
        // FindOrCreateAnonymousAsync prefers a signed-in row for the address, so the row this
        // request resolves to is not the one carrying the suppression. The check has to be on the
        // address, not the row it happened to pick.
        var address = NewAddress();
        await using (var seedCtx = fixture.CreateContext())
        {
            seedCtx.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = null, EmailNormalised = address, Origin = "Anonymous",
                CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
                SuppressionReason = "permanent-failure"
            });
            seedCtx.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = address,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seedCtx.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("missing@tld")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Request_RejectsAnImplausibleAddress_WithoutWritingAnything(string rubbish)
    {
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(rubbish, _listKey, NewClient());

        Assert.Equal(OpenSignupOutcome.InvalidAddress, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task Request_ForAClosedList_IsRefused()
    {
        await using var ctx = fixture.CreateContext();
        var list = await ctx.MailingLists.SingleAsync(l => l.Id == _listId);
        list.IsActive = false;
        await ctx.SaveChangesAsync();

        Assert.Equal(OpenSignupOutcome.NoSuchList,
            await Sut(ctx).RequestAsync(NewAddress(), _listKey, NewClient()));
    }

    // ── Names ───────────────────────────────────────────────────────────────

    private async Task SetNameCollectionAsync(NameCollection value)
    {
        await using var ctx = fixture.CreateContext();
        var list = await ctx.MailingLists.SingleAsync(l => l.Id == _listId);
        list.NameCollection = value;
        await ctx.SaveChangesAsync();
    }

    // Closing a list stops new members. A confirm link sent before it closed must not get round
    // that: the preview and the confirm both treat it as a link that is no longer valid.
    [Fact]
    public async Task Confirm_AfterTheListIsClosed_JoinsNothing()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var token = TokenFrom(CapturedUrl(_mailer));
        await using (var close = fixture.CreateContext())
        {
            await close.MailingLists.Where(l => l.Id == _listId)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.IsActive, false));
        }

        Assert.Null(await sut.PreviewConfirmAsync(token));
        var outcome = await sut.ConfirmAsync(token, null, null);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    // A list set to collect no names stores none, even when a hand-made POST to the confirm page
    // carries them. The request step already drops them; the confirm step must do the same.
    [Fact]
    public async Task Confirm_ForAListThatCollectsNoNames_StoresNoNames()
    {
        await SetNameCollectionAsync(NameCollection.None);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());

        var outcome = await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), "Zebedee", "Quennell");

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var membership = await verify.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriber.Id);
        Assert.Null(membership.FirstName);
        Assert.Null(membership.LastName);
    }

    [Fact]
    public async Task Request_WithNames_ParksThemOnTheConfirmationToken()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(
            address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var token = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id);
        Assert.Equal("Zebedee", token.PendingFirstName);
        Assert.Equal("Quennell", token.PendingLastName);
    }

    [Fact]
    public async Task Confirm_WithThePreviewedNamesUnchanged_CopiesThemToTheMembership_AndClearsTheToken()
    {
        // Models the real page: preview to prefill the form, then confirm with those same values.
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).RequestAsync(address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));
        }

        var confirmUrl = CapturedUrl(_mailer);
        var token = TokenFrom(confirmUrl);

        await using (var ctx = fixture.CreateContext())
        {
            var preview = await Sut(ctx).PreviewConfirmAsync(token);
            var outcome = await Sut(ctx).ConfirmAsync(token, preview!.FirstName, preview.LastName);
            Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        }

        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var membership = await verify.ListSubscriptions.SingleAsync(m => m.SubscriberId == subscriber.Id);
        Assert.Equal("Zebedee", membership.FirstName);
        Assert.Equal("Quennell", membership.LastName);

        var tokenRow = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress));
        Assert.Null(tokenRow.PendingFirstName);
        Assert.Null(tokenRow.PendingLastName);
    }

    [Fact]
    public async Task Request_RequiredListWithoutNames_IsInvalidName_AndWritesNothing()
    {
        await SetNameCollectionAsync(NameCollection.Required);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, Guid.NewGuid().ToString("N"), SubscriberNames.None);

        Assert.Equal(OpenSignupOutcome.InvalidName, outcome);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == address));
        await _mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(
            default!, default!, default!, default, default);
    }

    [Fact]
    public async Task Request_NoneList_IgnoresTypedNames()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(
            address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        await using var verify = fixture.CreateContext();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var token = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id);
        Assert.Null(token.PendingFirstName);
        Assert.Null(token.PendingLastName);
    }

    [Fact]
    public async Task Request_WithNames_DoesNotPassThemToTheMailer()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).RequestAsync(address, _listKey, Guid.NewGuid().ToString("N"), new SubscriberNames("Zebedee", "Quennell"));

        var call = _mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendListConfirmationAsync));
        var passedNames = (SubscriberNames?)call.GetArguments()[3];
        Assert.Equal(SubscriberNames.None, passedNames);
    }

    [Fact]
    public async Task Request_NormalisesTheAddress_SoCasingCannotCreateASecondRow()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.RequestAsync(address.ToUpperInvariant(), _listKey, NewClient());
        await sut.RequestAsync(address, _listKey, NewClient());

        Assert.Equal(1, await ctx.Subscribers.CountAsync(s => s.EmailNormalised == address));
    }

    // ── Rate limiting ───────────────────────────────────────────────────────

    [Fact]
    public async Task Request_StopsMailingOneAddressRepeatedly()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerAddressPerWindow = 2 });

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, "c1"));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, "c2"));
        // Third attempt from a different client still refused: the limit is on the target inbox,
        // not the source, so changing address does not buy another go.
        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, "c3"));
    }

    [Fact]
    public async Task Request_StopsOneSourceEnumeratingManyAddresses()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerClientPerWindow = 2 });
        var client = $"client-{Guid.NewGuid():N}";

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, client));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, client));
        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(NewAddress(), _listKey, client));
    }

    private string NewGmailLocal()
    {
        var local = $"o{Guid.NewGuid():N}"[..20];
        return $"{local[..6]}.{local[6..]}";
    }

    private string Track(string address)
    {
        _addresses.Add(address);
        return address;
    }

    [Fact]
    public async Task Request_PlusAndDotFormsOfOneMailbox_ShareTheAddressLimit_ButAreStoredAsTyped()
    {
        var local = NewGmailLocal();
        var bare = local.Replace(".", "");
        var first = Track($"{local}+one@gmail.com");
        var second = Track($"{bare}+two@googlemail.com");
        var third = Track($"{bare[..3]}.{bare[3..]}@gmail.com");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerAddressPerWindow = 2 });

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(first, _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(second, _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(third, _listKey, NewClient()));

        await using var verify = fixture.CreateContext();
        Assert.True(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == first));
        Assert.True(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == second));
    }

    [Fact]
    public async Task Request_PlusFormsOnAnyDomain_ShareTheAddressLimit()
    {
        var local = $"open-{Guid.NewGuid():N}";
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerAddressPerWindow = 1 });

        Assert.Equal(OpenSignupOutcome.Accepted,
            await sut.RequestAsync(Track($"{local}+a@example.test"), _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.RateLimited,
            await sut.RequestAsync(Track($"{local}+b@example.test"), _listKey, NewClient()));
    }

    [Fact]
    public async Task Request_StopsAtTheDailyCap_WhenTheHourlyLimitStillHasRoom()
    {
        var local = $"open-{Guid.NewGuid():N}";
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings
        {
            SignupsPerAddressPerWindow = 100, SignupsPerAddressPerDay = 2
        });

        Assert.Equal(OpenSignupOutcome.Accepted,
            await sut.RequestAsync(Track($"{local}+1@example.test"), _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.Accepted,
            await sut.RequestAsync(Track($"{local}+2@example.test"), _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.RateLimited,
            await sut.RequestAsync(Track($"{local}+3@example.test"), _listKey, NewClient()));
    }

    [Fact]
    public void Settings_HaveADailyCapAboveTheHourlyLimit_AndADayLongWindow()
    {
        var defaults = new NotificationAbuseSettings();

        Assert.True(defaults.SignupsPerAddressPerDay > defaults.SignupsPerAddressPerWindow);
        Assert.Equal(TimeSpan.FromHours(24), defaults.SignupDayWindow);
    }

    [Fact]
    public async Task Request_FromAClientOverItsLimit_DoesNotUseTheAddressAllowance()
    {
        var target = NewAddress();
        var client = NewClient();
        await using var ctx = fixture.CreateContext();
        var limitedClient = Sut(ctx, new NotificationAbuseSettings
        {
            SignupsPerClientPerWindow = 1, SignupsPerAddressPerWindow = 1
        });

        Assert.Equal(OpenSignupOutcome.Accepted, await limitedClient.RequestAsync(NewAddress(), _listKey, client));
        Assert.Equal(OpenSignupOutcome.RateLimited, await limitedClient.RequestAsync(target, _listKey, client));

        // The owner of the address, from their own network, still gets a link.
        Assert.Equal(OpenSignupOutcome.Accepted, await limitedClient.RequestAsync(target, _listKey, NewClient()));
    }

    // ── Service-wide ceiling ────────────────────────────────────────────────

    // The service-wide key is shared by every test in the database, so these tests seed it to a known
    // count and use a limit with room for requests that other tests make at the same time.
    private async Task SeedServiceWideCountAsync(int count, int limit)
    {
        await using var ctx = fixture.CreateContext();
        var limiter = TestRateLimiter.For(ctx);
        await limiter.ForgetAsync(SignupRateLimitKeys.ServiceWide);
        var window = new NotificationAbuseSettings().SignupWindow;
        for (var i = 0; i < count; i++)
            await limiter.TryAcquireAsync(SignupRateLimitKeys.ServiceWide, limit, window);
    }

    [Fact]
    public async Task Request_UnderTheServiceWideCeiling_IsAccepted()
    {
        await SeedServiceWideCountAsync(5, limit: 50);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsServiceWidePerWindow = 50 });

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, NewClient()));
    }

    [Fact]
    public async Task Request_AtTheServiceWideCeiling_IsRateLimited_AndLogsAWarningWithoutTheAddress()
    {
        const int limit = 50;
        var serviceWide = NewServiceWideKey();
        await FillPrivateServiceWideAsync(serviceWide, limit);
        var address = NewAddress();
        var logger = new WarningLogger();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsServiceWidePerWindow = limit },
            queue: queue, logger: logger, limiter: PrivateLimiter(ctx, serviceWide));

        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, NewClient()));

        Assert.Empty(queue.Queued);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("service-wide", warning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(address, warning, StringComparison.OrdinalIgnoreCase);
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.EmailNormalised == address));
    }

    [Fact]
    public async Task Request_RefusedByTheClientLimit_DoesNotTakeFromTheServiceWideBucket()
    {
        const int limit = 50;
        await SeedServiceWideCountAsync(5, limit);
        var client = NewClient();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings
        {
            SignupsServiceWidePerWindow = limit, SignupsPerClientPerWindow = 1
        });
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, client));

        // Enough refusals that, if each took a place, the bucket would be full.
        for (var i = 0; i < limit; i++)
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(NewAddress(), _listKey, client));

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, NewClient()));
    }

    [Fact]
    public async Task Request_RefusedByTheAddressLimit_DoesNotTakeFromTheServiceWideBucket()
    {
        const int limit = 50;
        await SeedServiceWideCountAsync(5, limit);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings
        {
            SignupsServiceWidePerWindow = limit, SignupsPerAddressPerWindow = 1
        });
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, NewClient()));

        for (var i = 0; i < limit; i++)
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, NewClient()));

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(NewAddress(), _listKey, NewClient()));
    }

    // The service-wide key is one row for the whole database. These tests give it a private row, so a
    // request from another test cannot move the count between the seed and the check.
    private sealed class PrivateServiceWideLimiter(IRateLimiter inner, string privateKey) : IRateLimiter
    {
        private string Map(string key) => key == SignupRateLimitKeys.ServiceWide ? privateKey : key;

        public Task<RateLimitDecision> AcquireAsync(
            string key, int limit, TimeSpan window, CancellationToken cancellationToken = default) =>
            inner.AcquireAsync(Map(key), limit, window, cancellationToken);

        public Task<bool> TryAcquireAsync(
            string key, int limit, TimeSpan window, CancellationToken cancellationToken = default) =>
            inner.TryAcquireAsync(Map(key), limit, window, cancellationToken);

        public Task RefundAsync(string key, RateLimitDecision acquired, CancellationToken cancellationToken = default) =>
            inner.RefundAsync(Map(key), acquired, cancellationToken);

        public Task ForgetAsync(string key, CancellationToken cancellationToken = default) =>
            inner.ForgetAsync(Map(key), cancellationToken);
    }

    private static string NewServiceWideKey() => $"signup:service:test-{Guid.NewGuid():N}";

    private static IRateLimiter PrivateLimiter(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string serviceWideKey) =>
        new PrivateServiceWideLimiter(TestRateLimiter.For(ctx), serviceWideKey);

    private async Task FillPrivateServiceWideAsync(string serviceWideKey, int limit)
    {
        await using var ctx = fixture.CreateContext();
        var limiter = TestRateLimiter.For(ctx);
        var window = new NotificationAbuseSettings().SignupWindow;
        for (var i = 0; i < limit; i++)
            await limiter.TryAcquireAsync(serviceWideKey, limit, window);
    }

    private async Task<int> SpentAsync(string key)
    {
        await using var ctx = fixture.CreateContext();
        var hashed = TestRateLimiter.HashOf(key);
        return await ctx.NotificationRateLimits.Where(r => r.Key == hashed)
            .Select(r => r.Count).SingleOrDefaultAsync();
    }

    [Fact]
    public async Task Request_RefusedByTheServiceWideLimit_SpendsNoClientOrAddressAttempt()
    {
        const int limit = 3;
        var serviceWide = NewServiceWideKey();
        await FillPrivateServiceWideAsync(serviceWide, limit);
        var address = NewAddress();
        var client = NewClient();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsServiceWidePerWindow = limit },
            limiter: PrivateLimiter(ctx, serviceWide));

        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, client));

        var mailbox = EmailAddressNormaliser.MailboxKey(address);
        Assert.Equal(0, await SpentAsync(SignupRateLimitKeys.Client(client)));
        Assert.Equal(0, await SpentAsync(SignupRateLimitKeys.Address(mailbox)));
        Assert.Equal(0, await SpentAsync(SignupRateLimitKeys.AddressDay(mailbox)));
    }

    [Fact]
    public async Task Request_RefusedByTheAddressLimit_SpendsNoClientAttempt()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerAddressPerWindow = 1 },
            limiter: PrivateLimiter(ctx, NewServiceWideKey()));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, NewClient()));

        var client = NewClient();
        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, client));

        Assert.Equal(0, await SpentAsync(SignupRateLimitKeys.Client(client)));
    }

    [Fact]
    public async Task Request_RefusedByTheDailyAddressLimit_SpendsNoClientOrHourlyAddressAttempt()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings
            {
                SignupsPerAddressPerWindow = 100, SignupsPerAddressPerDay = 1
            },
            limiter: PrivateLimiter(ctx, NewServiceWideKey()));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, NewClient()));

        var client = NewClient();
        Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, client));

        Assert.Equal(0, await SpentAsync(SignupRateLimitKeys.Client(client)));
        Assert.Equal(1, await SpentAsync(SignupRateLimitKeys.Address(EmailAddressNormaliser.MailboxKey(address))));
    }

    [Fact]
    public async Task Request_InParallel_NeverPassesTheServiceWideOrAddressLimit()
    {
        const int serviceWideLimit = 4;
        const int addressLimit = 2;
        var serviceWide = NewServiceWideKey();
        var local = $"open-{Guid.NewGuid():N}";
        var settings = new NotificationAbuseSettings
        {
            SignupsServiceWidePerWindow = serviceWideLimit, SignupsPerAddressPerWindow = addressLimit
        };

        // Half the requests name one mailbox, each in its own plus form so no two make the same
        // subscriber row. Both the address limit and the service-wide limit refuse some of them, and
        // the refunds of each refusal run at the same time as other requests.
        var addresses = Enumerable.Range(0, 16)
            .Select(i => i % 2 == 0 ? Track($"{local}+{i}@example.test") : NewAddress()).ToList();
        var shared = EmailAddressNormaliser.MailboxKey(addresses[0]);

        async Task<(string Address, OpenSignupOutcome Outcome)> OneAsync(string address)
        {
            await using var ctx = fixture.CreateContext();
            var sut = Sut(ctx, settings, limiter: PrivateLimiter(ctx, serviceWide));
            return (address, await sut.RequestAsync(address, _listKey, NewClient()));
        }

        var results = await Task.WhenAll(addresses.Select(OneAsync));

        var accepted = results.Where(r => r.Outcome == OpenSignupOutcome.Accepted).ToList();
        Assert.InRange(accepted.Count, 1, serviceWideLimit);
        Assert.InRange(accepted.Count(r => EmailAddressNormaliser.MailboxKey(r.Address) == shared), 0, addressLimit);
        Assert.InRange(await SpentAsync(serviceWide), serviceWideLimit, int.MaxValue);
    }

    [Fact]
    public async Task Request_AtTheServiceWideCeiling_LogsOneNamedWarningInTheWindow()
    {
        const int limit = 3;
        var serviceWide = NewServiceWideKey();
        await FillPrivateServiceWideAsync(serviceWide, limit);
        var logger = new WarningLogger();
        var addresses = new[] { NewAddress(), NewAddress(), NewAddress() };
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, new NotificationAbuseSettings { SignupsServiceWidePerWindow = limit },
            logger: logger, limiter: PrivateLimiter(ctx, serviceWide));

        foreach (var address in addresses)
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, _listKey, NewClient()));

        var warning = Assert.Single(logger.Warnings);
        Assert.Equal("SignupServiceWideLimitReached", Assert.Single(logger.WarningEventNames));
        Assert.StartsWith("Sign-up limit reached", warning);
        Assert.All(addresses, a => Assert.DoesNotContain(a, warning, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StepClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Each window that reaches the ceiling logs its own warning, so an operator sees every one.
    [Fact]
    public async Task Request_AtTheServiceWideCeiling_LogsAgainInTheNextWindow()
    {
        const int limit = 2;
        var serviceWide = NewServiceWideKey();
        var settings = new NotificationAbuseSettings { SignupsServiceWidePerWindow = limit };
        var clock = new StepClock(new DateTimeOffset(2042, 1, 2, 9, 0, 0, TimeSpan.Zero));
        var logger = new WarningLogger();
        await using var ctx = fixture.CreateContext();
        var limiter = new PrivateServiceWideLimiter(TestRateLimiter.For(ctx, clock), serviceWide);
        var sut = Sut(ctx, settings, logger: logger, limiter: limiter);

        for (var window = 0; window < 2; window++)
        {
            for (var i = 0; i < limit; i++)
                await limiter.TryAcquireAsync(SignupRateLimitKeys.ServiceWide, limit, settings.SignupWindow);
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(NewAddress(), _listKey, NewClient()));
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(NewAddress(), _listKey, NewClient()));
            clock.Now += settings.SignupWindow + TimeSpan.FromMinutes(1);
        }

        Assert.Equal(["SignupServiceWideLimitReached", "SignupServiceWideLimitReached"], logger.WarningEventNames);
    }

    // ── One live confirm link at a time ─────────────────────────────────────

    private static Task<int> ConfirmLinkCountAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string address) =>
        ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == address
            && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress));

    [Fact]
    public async Task Request_WhileALiveLinkExists_SendsNoSecondEmail_ButIsAccepted()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        var sut = Sut(ctx, queue: queue);

        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, NewClient()));
        Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestAsync(address, _listKey, NewClient()));

        Assert.Single(queue.Queued);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await ConfirmLinkCountAsync(verify, address));
    }

    // Anyone can type any address into the form. A repeat request for an address that has a live
    // link must not change what the link will record, or a stranger could put their own words on
    // the real owner's membership.
    [Fact]
    public async Task Request_WhileALiveLinkExists_KeepsTheNamesOfTheRequestThatMadeIt()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await SetNameCollectionAsync(NameCollection.Optional);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient(), new SubscriberNames("Jane", "Smith"));
        var token = TokenFrom(CapturedUrl(_mailer));

        await sut.RequestAsync(address, _listKey, NewClient(), new SubscriberNames("Rude", "Name"));

        var preview = await Sut(Fresh()).PreviewConfirmAsync(token);
        Assert.Equal("Jane", preview!.FirstName);
        Assert.Equal("Smith", preview.LastName);

        await using (var confirm = Fresh())
        {
            var outcome = await Sut(confirm).ConfirmAsync(token, preview.FirstName, preview.LastName);
            Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        }

        await using var verify = Fresh();
        var subscriber = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var membership = await verify.ListSubscriptions.SingleAsync(m => m.SubscriberId == subscriber.Id);
        Assert.Equal("Jane", membership.FirstName);
        Assert.Equal("Smith", membership.LastName);
    }

    [Fact]
    public async Task Request_AfterTheLinkHasExpired_SendsAFreshOne()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(ctx, new NotificationAbuseSettings { ConfirmationLifetime = TimeSpan.FromMinutes(-1) }, queue)
            .RequestAsync(address, _listKey, NewClient());

        await Sut(ctx, queue: queue).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(2, queue.Queued.Count);
    }

    [Fact]
    public async Task Request_AfterTheLinkWasRevoked_SendsAFreshOne()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        var sut = Sut(ctx, queue: queue);
        await sut.RequestAsync(address, _listKey, NewClient());
        await using (var revoke = fixture.CreateContext())
        {
            await revoke.SubscriberTokens
                .Where(t => t.Subscriber.EmailNormalised == address)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow));
        }

        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(2, queue.Queued.Count);
    }

    [Fact]
    public async Task Request_AfterConfirmingAndThenLeaving_SendsAFreshOne()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        var sut = Sut(ctx, queue: queue);
        await sut.RequestAsync(address, _listKey, NewClient());
        await sut.ConfirmAsync(TokenFrom(queue.Queued[0].ConfirmUrl), null, null);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        Assert.True(await tokens.RedeemAsync(await tokens.MintAsync(
            subscriber.Id, SubscriberTokenScope.UnsubscribeList, mailingListId: _listId)));

        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());

        Assert.Equal(2, queue.Queued.Count);
    }

    [Fact]
    public async Task Request_WithALiveLinkForAnotherList_StillSendsOneForThisList()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        var sut = Sut(ctx, queue: queue);

        await sut.RequestAsync(address, otherKey, NewClient());
        await sut.RequestAsync(address, _listKey, NewClient());

        Assert.Equal(2, queue.Queued.Count);
    }

    [Fact]
    public async Task Request_WhenTheQueueIsFull_RevokesTheLink_SoARepeatSendsAFreshOne()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx, queue: new ImmediateSignupConfirmationQueue(_mailer, accept: false))
            .RequestAsync(address, _listKey, NewClient());

        var queue = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());

        Assert.Single(queue.Queued);
    }

    // ── A lost confirmation never blocks a fresh one ─────────────────────────

    // The real gate, on its own context: the test queue starts the send without waiting for it.
    private SignupConfirmationGate RealGate() => new(Fresh());

    private static INotificationMailer MailerThat(Func<DirectSendResult> send)
    {
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(_ => send());
        return mailer;
    }

    private async Task BackdateAsync(string tokenHash, TimeSpan by)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriberTokens.Where(t => t.TokenHash == tokenHash)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedAtUtc, t => t.CreatedAtUtc - by));
    }

    [Fact]
    public async Task Request_WhenNotifyDoesNotSendTheEmail_ARepeatSendsAFreshOne()
    {
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(MailerThat(() => DirectSendResult.NotSent), gate: RealGate());
        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());
        await queue.DrainAsync();

        var again = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: again).RequestAsync(address, _listKey, NewClient());

        Assert.Single(again.Queued);
        Assert.NotEqual(queue.Queued[0].TokenHash, again.Queued[0].TokenHash);
    }

    [Fact]
    public async Task Request_WhenTheSendThrows_ARepeatSendsAFreshOne()
    {
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(
            MailerThat(() => throw new HttpRequestException("Status code 500")), gate: RealGate());
        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());
        Assert.IsType<HttpRequestException>(await Record.ExceptionAsync(queue.DrainAsync));

        var again = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: again).RequestAsync(address, _listKey, NewClient());

        Assert.Single(again.Queued);
    }

    // An email still in the in-memory queue when the pod stops is lost, and nothing records that.
    // Its link was never marked as emailed, so once the queue has had time to send it, a repeat
    // request treats it as lost and sends a fresh link.
    [Fact]
    public async Task Request_WhenTheQueuedEmailIsLost_ARepeatAfterTheGraceSendsAFreshOne()
    {
        var address = NewAddress();
        var lost = new ImmediateSignupConfirmationQueue(_mailer, lose: true);
        await Sut(Fresh(), queue: lost).RequestAsync(address, _listKey, NewClient());
        await BackdateAsync(lost.Queued[0].TokenHash, OpenSignupService.UnsentLinkGrace + TimeSpan.FromMinutes(1));

        var again = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: again).RequestAsync(address, _listKey, NewClient());

        Assert.Single(again.Queued);
    }

    // Inside the grace the email may still be waiting in the queue, so a repeat sends nothing.
    [Fact]
    public async Task Request_WhileTheFirstEmailMayStillBeQueued_ARepeatSendsNothing()
    {
        var address = NewAddress();
        var lost = new ImmediateSignupConfirmationQueue(_mailer, lose: true);
        await Sut(Fresh(), queue: lost).RequestAsync(address, _listKey, NewClient());

        var again = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: again).RequestAsync(address, _listKey, NewClient());

        Assert.Empty(again.Queued);
    }

    // A link whose email went stays the live link, however old, so the form cannot mail the inbox
    // again and again.
    [Fact]
    public async Task Request_WhenTheEmailWent_ARepeatLaterStillSendsNothing()
    {
        var address = NewAddress();
        var queue = new ImmediateSignupConfirmationQueue(_mailer, gate: RealGate());
        await Sut(Fresh(), queue: queue).RequestAsync(address, _listKey, NewClient());
        await queue.DrainAsync();
        await BackdateAsync(queue.Queued[0].TokenHash, OpenSignupService.UnsentLinkGrace + TimeSpan.FromMinutes(1));

        var again = new ImmediateSignupConfirmationQueue(_mailer);
        await Sut(Fresh(), queue: again).RequestAsync(address, _listKey, NewClient());

        Assert.Empty(again.Queued);
    }

    // ── A list that requires names enforces them at the confirm step too ────

    private async Task<string> RequestOnRequiredListAsync(string address)
    {
        await SetNameCollectionAsync(NameCollection.Required);
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient(), new SubscriberNames("Florence", "Nightingale"));
        return TokenFrom(CapturedUrl(_mailer));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    [InlineData("Florence", null)]
    [InlineData(null, "Nightingale")]
    public async Task Confirm_RequiredList_WithAMissingName_RefusesAndJoinsNothing(string? first, string? last)
    {
        var address = NewAddress();
        var token = await RequestOnRequiredListAsync(address);

        await using var ctx = fixture.CreateContext();
        var outcome = await Sut(ctx).ConfirmAsync(token, first, last);

        Assert.Equal(ConfirmSignupResult.InvalidName, outcome.Result);
        Assert.NotEmpty(outcome.NameErrors);
        await using var check = fixture.CreateContext();
        var subscriber = await check.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await check.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
        // The link is not spent, so the person can correct the form and try again.
        Assert.NotNull(await Sut(check).PreviewConfirmAsync(token));
    }

    [Fact]
    public async Task Confirm_RequiredList_WithBothNames_JoinsAndStoresThem()
    {
        var address = NewAddress();
        var token = await RequestOnRequiredListAsync(address);

        await using var ctx = fixture.CreateContext();
        var outcome = await Sut(ctx).ConfirmAsync(token, "Mary", "Seacole");

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        var membership = await ctx.ListSubscriptions.SingleAsync(s => s.MailingListId == _listId
            && s.Subscriber.EmailNormalised == address);
        Assert.Equal("Mary", membership.FirstName);
        Assert.Equal("Seacole", membership.LastName);
    }

    [Fact]
    public async Task Preview_RequiredList_ReportsThatNamesAreRequired()
    {
        var token = await RequestOnRequiredListAsync(NewAddress());

        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewConfirmAsync(token);

        Assert.Equal(NameCollection.Required, preview!.NameCollection);
    }

    // ── Older confirm links stop working once the address has acted ─────────

    // A bulk revoke does not update rows another context already tracks, so the checks after it read
    // through a context of their own, as the next web request would.
    private DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext Fresh() => fixture.CreateContext();

    private async Task<string> AddOtherListAsync(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
    {
        var key = $"other-{_otherListId:N}"[..30];
        ctx.MailingLists.Add(new MailingList
        {
            Id = _otherListId, Key = key, Name = "Other list", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return key;
    }

    [Fact]
    public async Task Confirm_RevokesTheOtherLiveLinksForTheSameAddressAndList()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var older = TokenFrom(CapturedUrl(_mailer));
        var newer = await MintSecondLinkAsync(address, _listId);

        Assert.Equal(ConfirmSignupResult.Confirmed, (await sut.ConfirmAsync(newer, null, null)).Result);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(older, null, null)).Result);
        Assert.Null(await Sut(Fresh()).PreviewConfirmAsync(older));
    }

    [Fact]
    public async Task Confirm_LeavesLinksForAnotherListAndAnotherAddressLive()
    {
        var address = NewAddress();
        var stranger = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var toConfirm = TokenFrom(CapturedUrl(_mailer));
        await sut.RequestAsync(address, otherKey, NewClient());
        var otherList = TokenFrom(CapturedUrl(_mailer));
        await sut.RequestAsync(stranger, _listKey, NewClient());
        var otherAddress = TokenFrom(CapturedUrl(_mailer));

        await sut.ConfirmAsync(toConfirm, null, null);

        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(otherList));
        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(otherAddress));
    }

    [Fact]
    public async Task Confirm_WithAnInvalidName_RevokesNothing()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await SetNameCollectionAsync(NameCollection.Optional);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var older = TokenFrom(CapturedUrl(_mailer));
        var newer = await MintSecondLinkAsync(address, _listId);

        var outcome = await sut.ConfirmAsync(newer, "<script>", null);

        Assert.Equal(ConfirmSignupResult.InvalidName, outcome.Result);
        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(older));
        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(newer));
    }

    [Fact]
    public async Task UnsubscribeFromTheList_ThenAnOldConfirmLink_DoesNotResubscribe()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var oldLink = TokenFrom(CapturedUrl(_mailer));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriber.Id, MailingListId = _listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var unsubscribe = await tokens.MintAsync(
            subscriber.Id, SubscriberTokenScope.UnsubscribeList, mailingListId: _listId);

        Assert.True(await tokens.RedeemAsync(unsubscribe));

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(oldLink, null, null)).Result);
        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task UnsubscribeFromOneList_LeavesTheConfirmLinkForAnotherListLive()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, otherKey, NewClient());
        var otherListLink = TokenFrom(CapturedUrl(_mailer));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var unsubscribe = await tokens.MintAsync(
            subscriber.Id, SubscriberTokenScope.UnsubscribeList, mailingListId: _listId);

        await tokens.RedeemAsync(unsubscribe);

        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(otherListLink));
    }

    [Fact]
    public async Task UnsubscribeFromEverything_RevokesEveryConfirmLinkForTheAddress()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var first = TokenFrom(CapturedUrl(_mailer));
        await sut.RequestAsync(address, otherKey, NewClient());
        var second = TokenFrom(CapturedUrl(_mailer));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var unsubscribe = await tokens.MintAsync(subscriber.Id, SubscriberTokenScope.UnsubscribeAll);

        await tokens.RedeemAsync(unsubscribe);
        // A second firing of the same link is still answered as done.
        Assert.True(await tokens.RedeemAsync(unsubscribe));

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(first, null, null)).Result);
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(second, null, null)).Result);
    }

    [Fact]
    public async Task Confirm_LeavesTheAddressesUnsubscribeLinkForTheSameListLive()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var link = TokenFrom(CapturedUrl(_mailer));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var unsubscribe = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
            subscriber.Id, SubscriberTokenScope.UnsubscribeList, mailingListId: _listId);

        Assert.Equal(ConfirmSignupResult.Confirmed, (await sut.ConfirmAsync(link, null, null)).Result);

        Assert.NotNull(await new SubscriberTokenService(Fresh(), new Fixtures.StubSettingService()).DescribeAsync(unsubscribe));
    }

    [Fact]
    public async Task UnsubscribeFromEverything_ClearsTheNamesParkedOnTheRevokedLinks()
    {
        await SetNameCollectionAsync(NameCollection.Optional);
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient(), new SubscriberNames("Zebedee", "Quennell"));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var unsubscribe = await tokens.MintAsync(subscriber.Id, SubscriberTokenScope.UnsubscribeAll);

        await tokens.RedeemAsync(unsubscribe);

        await using var verify = Fresh();
        var confirmRow = await verify.SubscriberTokens.SingleAsync(
            t => t.SubscriberId == subscriber.Id && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress));
        Assert.NotNull(confirmRow.RevokedAtUtc);
        Assert.Null(confirmRow.PendingFirstName);
        Assert.Null(confirmRow.PendingLastName);
    }

    [Fact]
    public async Task UnsubscribeFromOnePage_RevokesTheConfirmLinkForThatPageOnly()
    {
        var address = NewAddress();
        var pageId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var slug = pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"open-test-{slug}", Title = "Followed page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        try
        {
            await Sut(ctx).RequestAsync(address, _listKey, NewClient());
            var listLink = TokenFrom(CapturedUrl(_mailer));
            var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
            var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
            var pageLink = await tokens.MintAsync(
                subscriber.Id, SubscriberTokenScope.ConfirmAddress, pageNodeId: pageId);
            await ctx.SubscriberTokens.Where(t => t.PageNodeId == pageId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAtUtc, DateTime.UtcNow.AddDays(7)));
            var unsubscribe = await tokens.MintAsync(
                subscriber.Id, SubscriberTokenScope.UnsubscribePage, pageNodeId: pageId);

            Assert.True(await tokens.RedeemAsync(unsubscribe));

            Assert.Null(await Sut(Fresh()).PreviewConfirmAsync(pageLink));
            Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(listLink));
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.SubscriberTokens.Where(t => t.PageNodeId == pageId).ExecuteDeleteAsync();
            await cleanup.PageNodes.IgnoreQueryFilters().Where(p => p.Id == pageId).ExecuteDeleteAsync();
        }
    }

    // A list or page unsubscribe link that names no list or page removes nothing, so it must not
    // revoke anything either. Passing no target to the revoker would end every confirm link.
    [Theory]
    [InlineData(SubscriberTokenScope.UnsubscribeList)]
    [InlineData(SubscriberTokenScope.UnsubscribePage)]
    public async Task AnUnsubscribeLinkWithNoTarget_RevokesNoConfirmLink(SubscriberTokenScope scope)
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var link = TokenFrom(CapturedUrl(_mailer));
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var malformed = await tokens.MintAsync(subscriber.Id, scope);

        await tokens.RedeemAsync(malformed);

        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(link));
    }

    [Fact]
    public async Task Request_WhenNotifyFails_StillAcceptsSoTheVisitorSeesNoError()
    {
        // The row and the token are already written, so a link can be re-sent. A Notify outage is
        // ours, not the visitor's.
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.NotSent);

        await using var ctx = fixture.CreateContext();

        Assert.Equal(OpenSignupOutcome.Accepted,
            await Sut(ctx).RequestAsync(NewAddress(), _listKey, NewClient()));
    }

    // ── Signed-in leave and unfollow also end the confirm links ────────────

    private async Task<(Subscriber Subscriber, string Sub)> SignedInSubscriberAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string address)
    {
        var sub = $"dsi-{Guid.NewGuid():N}";
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        subscriber.UserSub = sub;
        await ctx.SaveChangesAsync();
        return (subscriber, sub);
    }

    [Fact]
    public async Task SignedInLeave_RevokesTheOldConfirmLinkForThatList()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var oldLink = TokenFrom(CapturedUrl(_mailer));
        var (subscriber, sub) = await SignedInSubscriberAsync(ctx, address);
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriber.Id, MailingListId = _listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).LeaveListAsync(sub, _listKey);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(oldLink, null, null)).Result);
        await using var verify = Fresh();
        Assert.False(await verify.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task SignedInLeave_LeavesTheConfirmLinkForAnotherListAndAnotherAddressLive()
    {
        var address = NewAddress();
        var stranger = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, otherKey, NewClient());
        var otherList = TokenFrom(CapturedUrl(_mailer));
        await sut.RequestAsync(stranger, _listKey, NewClient());
        var otherAddress = TokenFrom(CapturedUrl(_mailer));
        var (_, sub) = await SignedInSubscriberAsync(ctx, address);

        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).LeaveListAsync(sub, _listKey);

        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(otherList));
        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(otherAddress));
    }

    [Fact]
    public async Task SignedInLeave_WithAnUnknownListOrBlankUser_RevokesNothingAndDoesNotThrow()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RequestAsync(address, _listKey, NewClient());
        var link = TokenFrom(CapturedUrl(_mailer));
        var (_, sub) = await SignedInSubscriberAsync(ctx, address);
        var service = new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service());

        await service.LeaveListAsync(sub, "no-such-list");
        await service.LeaveListAsync("   ", _listKey);
        await service.LeaveListAsync($"dsi-unknown-{Guid.NewGuid():N}", _listKey);

        Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(link));
    }

    [Fact]
    public async Task SignedInUnfollow_RevokesTheOldConfirmLinkForThatPageOnly()
    {
        var address = NewAddress();
        var pageId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var slug = pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"open-test-{slug}", Title = "Followed page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        try
        {
            await Sut(ctx).RequestAsync(address, _listKey, NewClient());
            var listToken = TokenFrom(CapturedUrl(_mailer));
            var (subscriber, sub) = await SignedInSubscriberAsync(ctx, address);
            var pageToken = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
                subscriber.Id, SubscriberTokenScope.ConfirmAddress, pageNodeId: pageId);
            await ctx.SubscriberTokens.Where(t => t.PageNodeId == pageId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAtUtc, DateTime.UtcNow.AddDays(7)));
            Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(pageToken));

            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnfollowPageAsync(sub, pageId);

            Assert.Null(await Sut(Fresh()).PreviewConfirmAsync(pageToken));
            Assert.NotNull(await Sut(Fresh()).PreviewConfirmAsync(listToken));
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.SubscriberTokens.Where(t => t.PageNodeId == pageId).ExecuteDeleteAsync();
            await cleanup.PageNodes.IgnoreQueryFilters().Where(p => p.Id == pageId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task SignedInLeaveEverything_RevokesEveryConfirmLinkForTheAddress()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var otherKey = await AddOtherListAsync(ctx);
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, NewClient());
        var first = TokenFrom(CapturedUrl(_mailer));
        await sut.RequestAsync(address, otherKey, NewClient());
        var second = TokenFrom(CapturedUrl(_mailer));
        var (_, sub) = await SignedInSubscriberAsync(ctx, address);

        await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnsubscribeFromEverythingAsync(sub);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(first, null, null)).Result);
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await Sut(Fresh()).ConfirmAsync(second, null, null)).Result);
    }

    // ── The list must still be open to the address form ─────────────────────
    //
    // The controller checks the source page, and the service checks it again, so a caller that skips
    // the controller still cannot mail a list that no page opens to the form. The confirm link checks
    // it once more when it is used, as a page follow's link does.

    private static readonly Guid SourcePage = Guid.NewGuid();

    [Fact]
    public async Task Request_WhenNoPageOpensTheListToTheForm_StoresAndSendsNothing()
    {
        var address = NewAddress();
        var closed = new FakeSourceCheck { Open = false };
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx, sourceCheck: closed).RequestAsync(
            address, _listKey, NewClient(), sourcePageNodeId: SourcePage);

        Assert.Equal(OpenSignupOutcome.NoSuchList, outcome);
        Assert.Equal([SourcePage], closed.ListSourcesAsked);
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.EmailNormalised == address));
        await _mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task Request_KeepsTheSourcePageOnTheLink()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: SourcePage);

        var hash = SubscriberTokenService.HashForLookup(TokenFrom(CapturedUrl(_mailer)));
        Assert.Equal(SourcePage, (await ctx.SubscriberTokens.SingleAsync(t => t.TokenHash == hash)).PendingSourcePageNodeId);
    }

    [Fact]
    public async Task Confirm_AListLink_WhenThePageNoLongerOpensTheList_RefusesAndJoinsNothing()
    {
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: SourcePage);
        var token = TokenFrom(CapturedUrl(_mailer));

        sourceCheck.Open = false;
        sourceCheck.ListSourcesAsked.Clear();
        var outcome = await sut.ConfirmAsync(token, null, null);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        Assert.Equal([SourcePage], sourceCheck.ListSourcesAsked);
        var subscriber = await ctx.Subscribers.AsNoTracking().SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task Preview_AListLink_WhenThePageNoLongerOpensTheList_ShowsNothing()
    {
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: SourcePage);
        var token = TokenFrom(CapturedUrl(_mailer));

        sourceCheck.Open = false;

        Assert.Null(await sut.PreviewConfirmAsync(token));
    }

    [Fact]
    public async Task Confirm_AListLink_WhenThePageOpensTheListAgain_TheSameLinkWorks()
    {
        // A refused click spends nothing, as for a page follow.
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestAsync(address, _listKey, NewClient(), sourcePageNodeId: SourcePage);
        var token = TokenFrom(CapturedUrl(_mailer));
        sourceCheck.Open = false;
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(token, null, null)).Result);

        sourceCheck.Open = true;

        Assert.Equal(ConfirmSignupResult.Confirmed, (await sut.ConfirmAsync(token, null, null)).Result);
    }
}
