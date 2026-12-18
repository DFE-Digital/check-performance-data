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
/// Double opt-in for following a page without a DfE Sign-in account. It uses the same rules as an
/// open mailing-list sign-up: nothing is followed before the emailed link is clicked, the response
/// never shows whether an address is known, and the same rate limits apply.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class OpenPageFollowSignupTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<string> _addresses = [];
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();

    private OpenPageFollowSource Source(bool askName = false) => new(_pageId, "KS4 guidance", askName);

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"follow-test-{slug}", Title = "KS4 guidance",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _mailer.SendPageFollowConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId) || s.PageNodeId == _pageId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private string NewAddress()
    {
        var address = $"follow-{Guid.NewGuid():N}@example.test";
        _addresses.Add(address);
        return address;
    }

    private OpenSignupService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        NotificationAbuseSettings? abuse = null,
        IOpenSignupSourceCheck? sourceCheck = null) =>
        new(ctx,
            new SubscriberTokenService(ctx, new Fixtures.StubSettingService()),
            new ImmediateSignupConfirmationQueue(_mailer),
            TestRateLimiter.For(ctx), sourceCheck ?? new FakeSourceCheck(),
            Options.Create(abuse ?? new NotificationAbuseSettings()),
            NullLogger<OpenSignupService>.Instance,
            NoRules.Service());

    private static string NewClient() => $"client-{Guid.NewGuid():N}";

    private string CapturedToken()
    {
        var call = _mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendPageFollowConfirmationAsync));
        return ((string)call.GetArguments()[2]!).Split('/').Last();
    }

    private int ConfirmationsSent() => _mailer.ReceivedCalls()
        .Count(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendPageFollowConfirmationAsync));

    // ── Nothing is followed before the link is clicked ──────────────────────

    [Fact]
    public async Task Request_ReturnsWithoutWaitingForTheEmailToBeSent()
    {
        // A known address gets no email and returns at once, so a new one must not wait on Notify.
        var address = NewAddress();
        var neverSent = new TaskCompletionSource<DirectSendResult>();
        _mailer.SendPageFollowConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(neverSent.Task);
        await using var ctx = fixture.CreateContext();

        var request = Sut(ctx).RequestPageFollowAsync(address, Source(), NewClient());
        var finished = await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(request, finished);
        Assert.Equal(OpenSignupOutcome.Accepted, await request);
    }

    [Fact]
    public async Task Request_SendsAPageConfirmation_AndFollowsNothingYet()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestPageFollowAsync(address, Source(), NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, outcome);
        var subscriber = await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.UserSub);
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
        await _mailer.Received(1).SendPageFollowConfirmationAsync(
            address, "KS4 guidance", Arg.Is<string>(u => u.StartsWith("/notifications/confirm/")),
            Arg.Any<CancellationToken>());
        await _mailer.DidNotReceiveWithAnyArgs().SendListConfirmationAsync(default!, default!, default!);
    }

    // ── The page must still take sign-up without sign-in when the link is used ──

    [Fact]
    public async Task Confirm_WhenThePageNoLongerAllowsOpenSignUp_RefusesTheLinkAndFollowsNothing()
    {
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        var token = CapturedToken();

        sourceCheck.Open = false;
        var outcome = await sut.ConfirmAsync(token, null, null);

        Assert.Equal(ConfirmSignupResult.LinkInvalid, outcome.Result);
        var subscriber = await ctx.Subscribers.AsNoTracking().SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.ConfirmedAtUtc);
        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id));
    }

    [Fact]
    public async Task Request_WhenThePageOffersNoOpenFollow_IsRefusedAndStoresAndSendsNothing()
    {
        var address = NewAddress();
        var closed = new FakeSourceCheck { Open = false };
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx, sourceCheck: closed)
            .RequestPageFollowAsync(address, Source(), NewClient());

        Assert.Equal(OpenSignupOutcome.NoSuchList, outcome);
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.EmailNormalised == address));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == _pageId));
        Assert.Equal(0, ConfirmationsSent());
    }

    [Fact]
    public async Task Preview_WhenThePageNoLongerAllowsOpenSignUp_ShowsNothing()
    {
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        var token = CapturedToken();

        sourceCheck.Open = false;

        Assert.Null(await sut.PreviewConfirmAsync(token));
    }

    [Fact]
    public async Task Confirm_WhenThePageOpensAgain_TheSameLinkWorks()
    {
        // A refused click spends nothing: the link is not used up, so it works again once the
        // editor turns open sign-up back on.
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        var token = CapturedToken();
        sourceCheck.Open = false;
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(token, null, null)).Result);

        sourceCheck.Open = true;
        var outcome = await sut.ConfirmAsync(token, null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
    }

    [Fact]
    public async Task Preview_NamesThePage_WithoutChangingAnything()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());

        var preview = await sut.PreviewConfirmAsync(CapturedToken());

        Assert.NotNull(preview);
        Assert.Equal(_pageId, preview.PageNodeId);
        Assert.Equal("KS4 guidance", preview.ListName);
        Assert.Equal(NameCollection.None, preview.NameCollection);
        Assert.False(await ctx.PageSubscriptions.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task Confirm_FollowsThePage_ConfirmsTheAddress_AndCannotBeUsedTwice()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        var token = CapturedToken();

        var outcome = await sut.ConfirmAsync(token, null, null);

        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        Assert.Null(outcome.List);
        Assert.Equal("KS4 guidance", outcome.Page!.Title);
        Assert.Equal(_pageId, outcome.Page.Id);
        await using var read = fixture.CreateContext();
        var subscriber = await read.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.NotNull(subscriber.ConfirmedAtUtc);
        Assert.True(await read.PageSubscriptions.AnyAsync(s => s.SubscriberId == subscriber.Id && s.PageNodeId == _pageId));

        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(token, null, null)).Result);
    }

    // A follower with no DfE Sign-in account has no other way to reach their settings, so the
    // confirmed page gives them a link that opens them.
    [Fact]
    public async Task Confirm_GivesAFollowerWhoIsNotSignedIn_ALinkToTheirPreferences()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());

        var outcome = await sut.ConfirmAsync(CapturedToken(), null, null);

        Assert.NotNull(outcome.ManageToken);
        var prefs = await new TokenPreferencesService(ctx).GetAsync(outcome.ManageToken);
        Assert.Equal(_pageId, Assert.Single(prefs!.Pages).Id);
    }

    [Fact]
    public async Task Confirm_ForAnAddressWithADfESignInAccount_GivesNoPreferencesLink()
    {
        var address = NewAddress();
        var accountId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = accountId, UserSub = $"dsi-{accountId:N}", EmailNormalised = address, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());

        var outcome = await sut.ConfirmAsync(CapturedToken(), null, null);

        Assert.Null(outcome.ManageToken);
    }

    [Fact]
    public async Task Confirm_ForAPageThatWasDeleted_IsRefused()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        await ctx.PageNodes.Where(p => p.Id == _pageId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.DeletedDate, DateTime.UtcNow));

        Assert.Null(await sut.PreviewConfirmAsync(CapturedToken()));
        Assert.Equal(ConfirmSignupResult.LinkInvalid, (await sut.ConfirmAsync(CapturedToken(), null, null)).Result);
    }

    // ── Names, only when the widget asks for them ───────────────────────────

    [Fact]
    public async Task AWidgetThatAsksForAName_KeepsTheTypedName_UntilTheConfirmPageStoresIt()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: new FakeSourceCheck { AskName = true });
        await sut.RequestPageFollowAsync(address, Source(askName: true), NewClient(), new SubscriberNames("Sam", "Jones"));

        var preview = await sut.PreviewConfirmAsync(CapturedToken());
        Assert.Equal(NameCollection.Optional, preview!.NameCollection);
        Assert.Equal("Sam", preview.FirstName);

        await sut.ConfirmAsync(CapturedToken(), "Samuel", "Jones");

        await using var read = fixture.CreateContext();
        var follow = await read.PageSubscriptions.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal("Samuel", follow.FirstName);
        Assert.Equal("Jones", follow.LastName);
        var subscriber = await read.Subscribers.SingleAsync(s => s.EmailNormalised == address);
        Assert.Null(subscriber.DisplayName);
    }

    [Fact]
    public async Task AnEditorTurningNameCollectionOff_BeforeTheLinkIsClicked_DropsTheParkedNames()
    {
        var address = NewAddress();
        var sourceCheck = new FakeSourceCheck { AskName = true };
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, sourceCheck: sourceCheck);
        await sut.RequestPageFollowAsync(address, Source(askName: true), NewClient(), new SubscriberNames("Sam", "Jones"));
        var token = CapturedToken();

        sourceCheck.AskName = false;

        var preview = await sut.PreviewConfirmAsync(token);
        Assert.Equal(NameCollection.None, preview!.NameCollection);
        Assert.Null(preview.FirstName);
        Assert.Null(preview.LastName);

        await sut.ConfirmAsync(token, "Sam", "Jones");

        await using var read = fixture.CreateContext();
        var follow = await read.PageSubscriptions.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Null(follow.FirstName);
        Assert.Null(follow.LastName);
    }

    [Fact]
    public async Task AWidgetThatDoesNotAskForAName_IgnoresAnyNameSent()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient(), new SubscriberNames("Sam", "Jones"));

        Assert.Null((await sut.PreviewConfirmAsync(CapturedToken()))!.FirstName);
        await sut.ConfirmAsync(CapturedToken(), "Sam", "Jones");

        await using var read = fixture.CreateContext();
        var follow = await read.PageSubscriptions.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Null(follow.FirstName);
        Assert.Null(follow.LastName);
    }

    [Fact]
    public async Task ANameThatBreaksTheRules_IsRefused_BeforeAnythingIsWritten()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RequestPageFollowAsync(
            address, Source(askName: true), NewClient(), new SubscriberNames("https://spam.example", null));

        Assert.Equal(OpenSignupOutcome.InvalidName, outcome);
        Assert.False(await ctx.Subscribers.AnyAsync(s => s.EmailNormalised == address));
    }

    // ── Enumeration safety and abuse limits ─────────────────────────────────

    [Fact]
    public async Task AnAddressThatAlreadyFollowsThePage_IsAccepted_ButSentNothing()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        await sut.ConfirmAsync(CapturedToken(), null, null);
        var sentBefore = ConfirmationsSent();

        var again = await sut.RequestPageFollowAsync(address, Source(), NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, again);
        Assert.Equal(sentBefore, ConfirmationsSent());
    }

    [Fact]
    public async Task ARepeatRequestWhileTheLinkStillWorks_IsAccepted_ButSentNothing()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        var sentBefore = ConfirmationsSent();

        var again = await sut.RequestPageFollowAsync(address, Source(), NewClient());

        Assert.Equal(OpenSignupOutcome.Accepted, again);
        Assert.Equal(sentBefore, ConfirmationsSent());
    }

    [Fact]
    public async Task ASuppressedAddress_IsAccepted_ButSentNothing()
    {
        var address = NewAddress();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = Guid.NewGuid(), EmailNormalised = address, Origin = "Anonymous",
                CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
                SuppressionReason = SuppressionReasons.PermanentFailure
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        Assert.Equal(OpenSignupOutcome.Accepted, await Sut(ctx).RequestPageFollowAsync(address, Source(), NewClient()));
        Assert.Equal(0, ConfirmationsSent());
    }

    // A page follow and a list sign-up use one budget for each address, so page mode adds no
    // extra mail to one inbox.
    [Fact]
    public async Task ThePerAddressLimit_IsSharedWithListSignups()
    {
        var address = NewAddress();
        var listId = Guid.NewGuid();
        var listKey = $"follow-{listId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = listKey, Name = "Shared limit list", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        try
        {
            var sut = Sut(ctx, new NotificationAbuseSettings { SignupsPerAddressPerWindow = 1 });

            Assert.Equal(OpenSignupOutcome.Accepted, await sut.RequestPageFollowAsync(address, Source(), NewClient()));
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestPageFollowAsync(address, Source(), NewClient()));
            Assert.Equal(OpenSignupOutcome.RateLimited, await sut.RequestAsync(address, listKey, NewClient()));
        }
        finally
        {
            await ctx.MailingLists.Where(l => l.Id == listId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task AnAddressWithADfESignInAccount_FollowsWithThatAccount()
    {
        var address = NewAddress();
        var accountId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = accountId, UserSub = $"dsi-{accountId:N}", EmailNormalised = address, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        await sut.ConfirmAsync(CapturedToken(), null, null);

        await using var read = fixture.CreateContext();
        Assert.Equal(accountId, (await read.PageSubscriptions.SingleAsync(s => s.PageNodeId == _pageId)).SubscriberId);
        Assert.Equal(1, await read.Subscribers.CountAsync(s => s.EmailNormalised == address));
    }

    // ── The unsubscribe link in a page-change email ─────────────────────────

    [Fact]
    public async Task TheUnsubscribeLink_StopsAFollowerWhoIsNotSignedIn()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        await sut.ConfirmAsync(CapturedToken(), null, null);
        var subscriberId = (await ctx.Subscribers.SingleAsync(s => s.EmailNormalised == address)).Id;

        var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
        var unsubscribe = await tokens.MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, pageNodeId: _pageId);

        Assert.True(await tokens.RedeemAsync(unsubscribe));
        await using var read = fixture.CreateContext();
        Assert.False(await read.PageSubscriptions.AnyAsync(s => s.PageNodeId == _pageId));
    }

    // ── The whole chain to the email log ────────────────────────────────────

    // The browser tests read the confirmation link from the email log. This pins the chain they
    // rely on: the seeded template, the real mailer, and a body that holds the whole token.
    [Fact]
    public async Task TheSeededTemplate_PutsAWorkingConfirmLinkInTheLoggedEmailBody()
    {
        var address = NewAddress();
        await using var ctx = fixture.CreateContext();
        var settings = Options.Create(new DfE.CheckPerformanceData.Application.Notify.NotifySettings { LinkBaseUrl = "https://cpd.example" });
        var templates = new EmailTemplateService(ctx, settings);
        // Only this template: other classes in the shared database create the page-changed one
        // themselves, and a seeded copy would collide with theirs.
        await templates.EnsureSystemTemplatesAsync(EmailTemplateCatalogue.SystemTemplates
            .Where(t => t.Key == EmailTemplateCatalogue.PageFollowConfirmationKey).ToList());

        var client = Substitute.For<DfE.CheckPerformanceData.Application.Notify.INotifyEmailClient>();
        client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DfE.CheckPerformanceData.Application.Notify.NotifySendResult { Id = "fake" });
        var runtime = Substitute.For<DfE.CheckPerformanceData.Application.Notify.INotifyRuntime>();
        runtime.GetChannelAsync(Arg.Any<DfE.CheckPerformanceData.Application.Notify.NotifyChannelPurpose>(), Arg.Any<CancellationToken>())
            .Returns(new DfE.CheckPerformanceData.Application.Notify.NotifyChannel(
                client, null, true, DfE.CheckPerformanceData.Application.Notify.NotifyMockReason.NoKey, "template", null));
        var log = Substitute.For<IEmailLog>();
        EmailLogRecord? logged = null;
        await log.RecordAsync(Arg.Do<EmailLogRecord>(r => logged = r), Arg.Any<CancellationToken>());
        var mailer = new DfE.CheckPerformanceData.Infrastructure.Notify.NotificationMailer(
            runtime, settings, templates, log, NullLogger<DfE.CheckPerformanceData.Infrastructure.Notify.NotificationMailer>.Instance);
        var queue = new ImmediateSignupConfirmationQueue(mailer);
        var sut = new OpenSignupService(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), queue, TestRateLimiter.For(ctx), new FakeSourceCheck(),
            Options.Create(new NotificationAbuseSettings()), NullLogger<OpenSignupService>.Instance, NoRules.Service());

        await sut.RequestPageFollowAsync(address, Source(), NewClient());
        await queue.DrainAsync();

        Assert.NotNull(logged);
        Assert.Null(logged.OutcomeDetail is { } detail && detail.Contains("not allowed") ? detail : null);
        Assert.Equal("page-follow-confirmation", logged.ClientReference);
        Assert.Equal("Confirm you want emails about KS4 guidance", logged.Subject);
        var body = (string)logged.Personalisation["body"]!;
        Assert.Contains("you can ignore this email", body);
        var match = System.Text.RegularExpressions.Regex.Match(body, @"https://cpd\.example/notifications/confirm/([A-Za-z0-9_-]+)\)");
        Assert.True(match.Success, body);
        Assert.NotNull(await sut.PreviewConfirmAsync(match.Groups[1].Value));
    }
}
