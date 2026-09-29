using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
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
            .Returns(true);
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
    }

    private string NewAddress()
    {
        var address = $"open-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return address;
    }

    private OpenSignupService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        NotificationAbuseSettings? abuse = null) =>
        new(ctx,
            new SubscriberTokenService(ctx),
            _mailer,
            new PostgresRateLimiter(ctx),
            Options.Create(abuse ?? new NotificationAbuseSettings()),
            NullLogger<OpenSignupService>.Instance);

    private static string CapturedUrl(INotificationMailer mailer)
    {
        var call = mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendListConfirmationAsync));
        return (string)call.GetArguments()[2]!;
    }

    private static string TokenFrom(string confirmUrl) => confirmUrl.Split('/').Last();

    // ── Nothing joins before the link is clicked ────────────────────────────

    [Fact]
    public async Task Request_CreatesAnUnconfirmedSubscriber_AndJoinsNothingYet()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, "client-1");

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.UserSub);
        Assert.Equal("Anonymous", subscriber.Origin);
        // Unconfirmed: nothing may email this row until the link is clicked.
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task Confirm_JoinsTheList_AndMarksTheAddressConfirmed()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, "client-1");

        var outcome = await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        Assert.Equal("KS4 updates", outcome.List!.Name);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.NotNull(subscriber.ConfirmedAtUtc);
        Assert.True(await ctx.ListSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task Confirm_IsSingleUse()
    {
        // Unlike an unsubscribe token. This one grants joining something, so a replayed link is
        // worth having; an unsubscribe link only ever takes away.
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, "client-1");
        var token = TokenFrom(CapturedUrl(_mailer));

        Assert.Equal(ConfirmSignupResult.Confirmed, (await sut.ConfirmAsync(token, null, null)).Result);
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(token, null, null)).Result);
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
        await sut.RequestAsync(address, _listKey, "client-1");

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
        await sut.RequestAsync(address, _listKey, "client-1");
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);

        var unsubscribeToken = await new SubscriberTokenService(ctx)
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
    public async Task Request_ForAnAddressAlreadyConfirmedOnTheList_SendsNothing_ButStillReportsAccepted()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestAsync(address, _listKey, "client-1");
        await sut.ConfirmAsync(TokenFrom(CapturedUrl(_mailer)), null, null);
        _mailer.ClearReceivedCalls();

        var outcome = await sut.RequestAsync(address, _listKey, "client-2");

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

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, "client-1");

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(
            t => t.Subscriber.EmailNormalised == address));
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

        var outcome = await Sut(ctx).RequestAsync(address, _listKey, "client-1");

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

        var outcome = await Sut(ctx).RequestAsync(rubbish, _listKey, "client-1");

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
            await Sut(ctx).RequestAsync(NewAddress(), _listKey, "client-1"));
    }

    // ── Names ───────────────────────────────────────────────────────────────

    private async Task SetNameCollectionAsync(NameCollection value)
    {
        await using var ctx = fixture.CreateContext();
        var list = await ctx.MailingLists.SingleAsync(l => l.Id == _listId);
        list.NameCollection = value;
        await ctx.SaveChangesAsync();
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

        var tokenRow = await verify.SubscriberTokens.SingleAsync(t => t.SubscriberId == subscriber.Id);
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

        await sut.RequestAsync(address.ToUpperInvariant(), _listKey, "client-1");
        await sut.RequestAsync(address, _listKey, "client-2");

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

    [Fact]
    public async Task Request_WhenNotifyFails_StillAcceptsSoTheVisitorSeesNoError()
    {
        // The row and the token are already written, so a link can be re-sent. A Notify outage is
        // ours, not the visitor's.
        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await using var ctx = fixture.CreateContext();

        Assert.Equal(OpenSignupOutcome.Accepted,
            await Sut(ctx).RequestAsync(NewAddress(), _listKey, "client-1"));
    }
}
