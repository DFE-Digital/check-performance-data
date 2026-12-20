using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The email log masks every token, so a resend gets fresh links from the token service, or it is
/// refused. It never sends a masked link.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailLinkRenewerTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Host = "https://cpd.example.gov.uk";
    private const string AnyToken = "AbCdEf123_AbCdEf123-AbCdEf123_AbCdEf123xy";

    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _listId = Guid.NewGuid();
    private readonly string _listKey = $"renew-{Guid.NewGuid():N}";
    private readonly Guid _otherListId = Guid.NewGuid();
    private readonly string _otherListKey = $"renew-{Guid.NewGuid():N}";
    private readonly Guid _otherPageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];
    private readonly List<string> _addresses = [];
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = Guid.NewGuid().ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"renew-{slug}", Title = "Renew page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.PageNodes.Add(new PageNode
        {
            Id = _otherPageId, Segment = $"o{slug}", Path = $"renew-o{slug}", Title = "Other page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "News", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.MailingLists.Add(new MailingList
        {
            Id = _otherListId, Key = _otherListKey, Name = "Updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _mailer.SendListConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<SubscriberNames?>(),
                Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
        _mailer.SendPageFollowConfirmationAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(DirectSendResult.Sent);
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => _logIds.Contains(e.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        _subscriberIds.AddRange(await ctx.Subscribers
            .Where(s => _addresses.Contains(s.EmailNormalised)).Select(s => s.Id).ToListAsync());
        await ctx.ListSubscriptions.Where(s => s.MailingListId == _listId || s.MailingListId == _otherListId)
            .ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => s.PageNodeId == _pageId || s.PageNodeId == _otherPageId)
            .ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId || p.Id == _otherPageId)
            .ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => l.Id == _listId || l.Id == _otherListId)
            .ExecuteDeleteAsync();
    }

    private static EmailLinkRenewer Sut(
        PortalDbContext ctx, IOpenSignupSourceCheck? sourceCheck = null, string? linkBaseUrl = Host) =>
        new(ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), Options.Create(new NotificationAbuseSettings()),
            sourceCheck ?? new FakeSourceCheck(), Options.Create(new NotifySettings { LinkBaseUrl = linkBaseUrl }));

    private static string NewAddress() => $"{Guid.NewGuid():N}@school.test";

    private async Task<Guid> AddSubscriberAsync(string email, bool follows = true, bool signedIn = false)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = email,
            Origin = signedIn ? "SignedIn" : "Anonymous", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        if (follows)
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> AddSendAsync()
    {
        var id = Guid.NewGuid();
        _sendIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Changed",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<string> MintAsync(Guid subscriberId, SubscriberTokenScope scope, Guid? pageId = null)
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(subscriberId, scope, pageId);
    }

    private async Task<int> TokenCountAsync(Guid subscriberId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.CountAsync(t => t.SubscriberId == subscriberId);
    }

    // A row as the email log stores it: every value passes through the same masking as a write.
    private static EmailLogEntryView Stored(
        string recipient, string? clientReference, string body, string? unsubscribeUrl,
        string templateKey = "Generic", Dictionary<string, string?>? personalisation = null) => new()
    {
        Id = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow, Source = EmailLogSource.Module,
        TemplateKey = templateKey, Recipient = recipient, Subject = "Page changed",
        Personalisation = (personalisation ?? new Dictionary<string, string?>
            {
                ["subject"] = "Page changed", ["body"] = body
            })
            .ToDictionary(kv => kv.Key, kv => EmailLinkRedaction.Redact(kv.Value)),
        ClientReference = clientReference,
        UnsubscribeUrl = EmailLinkRedaction.Redact(unsubscribeUrl),
        Outcome = EmailLogOutcome.Sent
    };

    private static string TokenAfter(string text, string prefix)
    {
        var at = text.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {prefix} link in: {text}");
        var rest = text[(at + prefix.Length)..];
        var end = rest.IndexOfAny([')', ' ', '/', '"']);
        return end < 0 ? rest : rest[..end];
    }

    private async Task AssertLiveAsync(string token, Guid subscriberId, SubscriberTokenScope scope, Guid? pageId)
    {
        await using var ctx = fixture.CreateContext();
        var hash = SubscriberTokenService.HashForLookup(token);
        var row = await ctx.SubscriberTokens.SingleOrDefaultAsync(t => t.TokenHash == hash);
        Assert.NotNull(row);
        Assert.Equal(subscriberId, row.SubscriberId);
        Assert.Equal(scope.ToString(), row.Scope);
        Assert.Equal(pageId, row.PageNodeId);
        Assert.Null(row.UsedAtUtc);
    }

    [Fact]
    public async Task APageChangeEmail_GetsFreshUnsubscribeAndPreferencesLinks_ThatAreLiveTokens()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var oldUnsubscribe = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var oldManage = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications/preferences/{oldManage}) or [stop]({Host}/notifications/unsubscribe/{oldUnsubscribe}).",
            $"{Host}/notifications/unsubscribe/{oldUnsubscribe}");

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var body = renewed.Personalisation["body"]!;
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(body));
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(renewed.UnsubscribeUrl));
        Assert.DoesNotContain(EmailLinkRedaction.Marker, body);

        var unsubscribe = TokenAfter(body, EmailLinkRedaction.UnsubscribePrefix);
        var manage = TokenAfter(body, EmailLinkRedaction.PreferencesPrefix);
        Assert.NotEqual(oldUnsubscribe, unsubscribe);
        Assert.NotEqual(oldManage, manage);
        Assert.Equal($"{Host}/notifications/unsubscribe/{unsubscribe}", renewed.UnsubscribeUrl);
        await AssertLiveAsync(unsubscribe, subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        await AssertLiveAsync(manage, subscriberId, SubscriberTokenScope.ManagePreferences, null);
    }

    // A masked link is filled only when it points at this service now. A link to the host that the
    // first send used, or one that merely looks like a token path, must never receive a live token.
    [Theory]
    [InlineData("[Manage](https://old-host.example/notifications/preferences/[redacted])")]
    [InlineData("[Manage](https://evil.example/r?u=https://cpd.example.gov.uk/notifications/preferences/[redacted])")]
    [InlineData("[Manage](https://cpd.example.gov.uk.evil.example/notifications/preferences/[redacted])")]
    [InlineData("[Manage](https://cpd.example.gov.uk/redirect?to=/notifications/preferences/[redacted])")]
    [InlineData("[Manage](http://cpd.example.gov.uk/notifications/preferences/[redacted])")]
    [InlineData("[Manage](/notifications/preferences/[redacted])")]
    public async Task AMaskedLink_NotUnderTheCurrentBase_IsNotRenewed_AndLeavesNoLiveToken(string body)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var entry = Stored(email, sendId.ToString(), body, unsubscribeUrl: null);

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.Null(renewed);
        Assert.Equal(0, await TokenCountAsync(subscriberId));
    }

    [Fact]
    public async Task AMaskedLink_WithNoBaseConfigured_IsRenewedOnlyWhenRootRelative()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();

        await using var ctx = fixture.CreateContext();
        var relative = Stored(email, sendId.ToString(), "[Manage](/notifications/preferences/[redacted])", null);
        var absolute = Stored(email, sendId.ToString(), $"[Manage]({Host}/notifications/preferences/[redacted])", null);

        Assert.Null(await Sut(ctx, linkBaseUrl: null).RenewAsync(absolute));
        Assert.Equal(0, await TokenCountAsync(subscriberId));
        Assert.NotNull(await Sut(ctx, linkBaseUrl: null).RenewAsync(relative));
    }

    // A resend that sends nothing after the renewal leaves no live link behind.
    [Fact]
    public async Task RevokeUnsent_RevokesTheFreshUnsubscribeAndPreferencesLinks()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var oldUnsubscribe = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var oldManage = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications/preferences/{oldManage}) or [stop]({Host}/notifications/unsubscribe/{oldUnsubscribe}).",
            $"{Host}/notifications/unsubscribe/{oldUnsubscribe}");

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);
        Assert.NotNull(renewed);
        await Sut(ctx).RevokeUnsentAsync(entry, renewed);

        var body = renewed.Personalisation["body"]!;
        var fresh = new[]
        {
            TokenAfter(body, EmailLinkRedaction.UnsubscribePrefix), TokenAfter(body, EmailLinkRedaction.PreferencesPrefix)
        }.Select(SubscriberTokenService.HashForLookup).ToList();
        var rows = await ctx.SubscriberTokens.AsNoTracking().Where(t => fresh.Contains(t.TokenHash)).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.NotNull(r.RevokedAtUtc));

        // The links the first email holds are not the renewer's to end.
        var old = new[] { oldUnsubscribe, oldManage }.Select(SubscriberTokenService.HashForLookup).ToList();
        Assert.All(await ctx.SubscriberTokens.AsNoTracking().Where(t => old.Contains(t.TokenHash)).ToListAsync(),
            r => Assert.Null(r.RevokedAtUtc));
    }


    // An unsubscribe can revoke the source token after the plan has read it. The mint then locks the
    // token and re-checks it, so no fresh confirm link comes out of a revoked sign-up.
    [Fact]
    public async Task AConfirmation_WhoseSourceTokenIsRevokedAfterTheCheck_MintsNothing()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, false);
        var tokensBefore = await TokenCountAsync(email);

        var check = new FakeSourceCheck
        {
            DuringListCheck = async () =>
            {
                await using var other = fixture.CreateContext();
                await other.SubscriberTokens.Where(t => t.Id == entry.ConfirmTokenId)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow));
            }
        };

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx, check).RenewAsync(entry));
        Assert.Equal(tokensBefore, await TokenCountAsync(email));
    }
    // A fresh confirm link that no email holds is revoked, so a repeat sign-up request sends a new one.
    [Fact]
    public async Task RevokeUnsent_RevokesTheFreshConfirmLink()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, false);

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);
        Assert.NotNull(renewed);
        await Sut(ctx).RevokeUnsentAsync(entry, renewed);

        var row = await ctx.SubscriberTokens.AsNoTracking()
            .SingleAsync(t => t.TokenHash == SubscriberTokenService.HashForLookup(ConfirmTokenOf(renewed)));
        Assert.NotNull(row.RevokedAtUtc);
    }

    // The outbox sends a page email only to a confirmed row, so the links go to that row.
    [Fact]
    public async Task APageChangeEmail_ToAnAddressWithAnUnconfirmedSecondRow_RenewsTheConfirmedFollower()
    {
        var email = NewAddress();
        var confirmedId = await AddSubscriberAsync(email, signedIn: true);
        var unconfirmedId = await AddSubscriberAsync(email);
        await using (var seed = fixture.CreateContext())
        {
            await seed.Subscribers.Where(s => s.Id == unconfirmedId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ConfirmedAtUtc, (DateTime?)null));
        }
        var sendId = await AddSendAsync();
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{AnyToken}).", $"{Host}/notifications/unsubscribe/{AnyToken}");

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var unsubscribe = TokenAfter(renewed.Personalisation["body"]!, EmailLinkRedaction.UnsubscribePrefix);
        await AssertLiveAsync(unsubscribe, confirmedId, SubscriberTokenScope.UnsubscribePage, _pageId);
        Assert.Equal(0, await TokenCountAsync(unconfirmedId));
    }

    [Fact]
    public async Task APageChangeEmail_ToAnUnconfirmedFollowerOnly_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        await using (var seed = fixture.CreateContext())
        {
            await seed.Subscribers.Where(s => s.Id == subscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ConfirmedAtUtc, (DateTime?)null));
        }
        var sendId = await AddSendAsync();
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{AnyToken}).", $"{Host}/notifications/unsubscribe/{AnyToken}");

        await using var ctx = fixture.CreateContext();

        Assert.Contains("no longer follows", await Sut(ctx).RefuseAsync(entry));
    }

    // A list welcome and a summary always carry an unsubscribe link, and the log masks it. Fresh
    // links are made only for a page change, a confirmation or a welcome, so these are refused
    // before the resend guard runs.
    [Theory]
    [InlineData(NotificationSendKinds.ListWelcome)]
    [InlineData(NotificationSendKinds.DailyDigest)]
    [InlineData(NotificationSendKinds.WeeklyDigest)]
    public async Task AListWelcomeOrSummary_FromTheOutbox_IsRefused_AsItsLinksCannotBeMade(string kind)
    {
        var email = NewAddress();
        await AddSubscriberAsync(email);
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using (var seed = fixture.CreateContext())
        {
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = kind, Subject = "Sent",
                MailingListId = kind == NotificationSendKinds.ListWelcome ? _listId : null,
                CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
            });
            await seed.SaveChangesAsync();
        }
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{AnyToken}).", $"{Host}/notifications/unsubscribe/{AnyToken}");

        await using var ctx = fixture.CreateContext();

        Assert.Contains("Fresh links can be made only for", await Sut(ctx).RefuseAsync(entry));
    }

    [Fact]
    public async Task APageChangeEmail_ToASignedInFollower_GetsOnlyAFreshUnsubscribeLink()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var sendId = await AddSendAsync();
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications) or [stop]({Host}/notifications/unsubscribe/{old}).",
            $"{Host}/notifications/unsubscribe/{old}");

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        Assert.Contains($"[Manage]({Host}/notifications)", renewed.Personalisation["body"]);
        Assert.Equal(2, await TokenCountAsync(subscriberId));
    }

    [Fact]
    public async Task APageChangeEmail_SentBeforeTheFollowerSignedIn_DoesNotMintADeadPreferencesLinkOnResend()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var sendId = await AddSendAsync();
        var oldUnsubscribe = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var oldManage = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications/preferences/{oldManage}) or [stop]({Host}/notifications/unsubscribe/{oldUnsubscribe}).",
            $"{Host}/notifications/unsubscribe/{oldUnsubscribe}");

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var body = renewed.Personalisation["body"]!;
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(body));
        Assert.Contains($"[Manage]({Host}/notifications)", body);
        Assert.DoesNotContain(EmailLinkRedaction.PreferencesPrefix, body);
        Assert.Equal(3, await TokenCountAsync(subscriberId));
        Assert.Equal(1, await ctx.SubscriberTokens.CountAsync(
            t => t.SubscriberId == subscriberId && t.Scope == nameof(SubscriberTokenScope.ManagePreferences)));
    }

    // --- Confirmations: a fresh confirm link for the same pending sign-up ---

    private OpenSignupService Signups(PortalDbContext ctx) =>
        new(ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), new ImmediateSignupConfirmationQueue(_mailer), TestRateLimiter.For(ctx), new FakeSourceCheck { AskName = true },
            Options.Create(new NotificationAbuseSettings()), NullLogger<OpenSignupService>.Instance, NoRules.Service());

    private string NewSignupAddress()
    {
        var address = NewAddress();
        _addresses.Add(address);
        return address;
    }

    // The confirm link the sign-up handed the mailer, made absolute as the mailer makes it.
    private string CapturedConfirmUrl(string method) =>
        Host + (string)_mailer.ReceivedCalls().Last(c => c.GetMethodInfo().Name == method).GetArguments()[2]!;

    private async Task<string> RequestListAsync(string email, string? listKey = null)
    {
        await using var ctx = fixture.CreateContext();
        await Signups(ctx).RequestAsync(email, listKey ?? _listKey, $"client-{Guid.NewGuid():N}");
        return CapturedConfirmUrl(nameof(INotificationMailer.SendListConfirmationAsync));
    }

    private async Task<string> RequestPageFollowAsync(string email, SubscriberNames? names = null)
    {
        await using var ctx = fixture.CreateContext();
        await Signups(ctx).RequestPageFollowAsync(
            email, new OpenPageFollowSource(_pageId, "Renew page", AskName: names is not null),
            $"client-{Guid.NewGuid():N}", names);
        return CapturedConfirmUrl(nameof(INotificationMailer.SendPageFollowConfirmationAsync));
    }

    // The id of the token row that the first send carried, as the log keeps it.
    private Guid ConfirmTokenIdOf(string confirmUrl)
    {
        using var ctx = fixture.CreateContext();
        var hash = SubscriberTokenService.HashForLookup(TokenAfter(confirmUrl, EmailLinkRedaction.ConfirmPrefix));
        return ctx.SubscriberTokens.Where(t => t.TokenHash == hash).Select(t => t.Id).Single();
    }

    private EmailLogEntryView ListConfirmationRow(
        string email, string confirmUrl, bool fallback, string listName = "News") =>
        ListConfirmationRowCore(email, confirmUrl, fallback, listName) with
        {
            ConfirmTokenId = ConfirmTokenIdOf(confirmUrl)
        };

    private EmailLogEntryView PageConfirmationRow(string email, string confirmUrl, bool notSent) =>
        PageConfirmationRowCore(email, confirmUrl, notSent) with { ConfirmTokenId = ConfirmTokenIdOf(confirmUrl) };

    private static EmailLogEntryView ListConfirmationRowCore(
        string email, string confirmUrl, bool fallback, string listName) =>
        fallback
            ? Stored(email, EmailLogTemplateKeys.ListSignupConfirmationReference, body: "", unsubscribeUrl: null,
                templateKey: EmailLogTemplateKeys.ListSignupConfirmation,
                personalisation: new Dictionary<string, string?> { ["list name"] = listName, ["confirm url"] = confirmUrl })
            : Stored(email, EmailLogTemplateKeys.ListSignupConfirmationReference,
                $"[Confirm your email address]({confirmUrl})", unsubscribeUrl: null);

    private static EmailLogEntryView PageConfirmationRowCore(string email, string confirmUrl, bool notSent) =>
        notSent
            ? Stored(email, EmailLogTemplateKeys.PageFollowConfirmationReference, body: "", unsubscribeUrl: null,
                templateKey: EmailLogTemplateKeys.PageFollowConfirmation,
                personalisation: new Dictionary<string, string?> { ["PageTitle"] = "Renew page", ["ConfirmUrl"] = confirmUrl })
            : Stored(email, EmailLogTemplateKeys.PageFollowConfirmationReference,
                $"[Confirm that you want to follow the page]({confirmUrl})", unsubscribeUrl: null);

    private static string ConfirmTokenOf(EmailLogEntryView renewed) =>
        TokenAfter(
            renewed.Personalisation.Values.Single(v => v is not null && v.Contains(EmailLinkRedaction.ConfirmPrefix))!,
            EmailLinkRedaction.ConfirmPrefix);

    private async Task<int> TokenCountAsync(string email)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == email);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListConfirmation_GetsAFreshConfirmLink_ThatJoinsTheList(bool fallback)
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback);

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var fresh = ConfirmTokenOf(renewed);
        Assert.NotEqual(TokenAfter(original, EmailLinkRedaction.ConfirmPrefix), fresh);
        var row = await ctx.SubscriberTokens.AsNoTracking()
            .SingleAsync(t => t.TokenHash == SubscriberTokenService.HashForLookup(fresh));
        Assert.Equal(nameof(SubscriberTokenScope.ConfirmAddress), row.Scope);
        Assert.Equal(_listId, row.MailingListId);
        Assert.NotNull(row.ExpiresAtUtc);
        Assert.Null(row.UsedAtUtc);

        var outcome = await Signups(ctx).ConfirmAsync(fresh, null, null);
        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        Assert.True(await ctx.ListSubscriptions.AnyAsync(
            s => s.MailingListId == _listId && s.Subscriber.EmailNormalised == email));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APageFollowConfirmation_GetsAFreshConfirmLink_ThatFollowsThePage(bool notSent)
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email);
        var entry = PageConfirmationRow(email, original, notSent);

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var fresh = ConfirmTokenOf(renewed);
        Assert.NotEqual(TokenAfter(original, EmailLinkRedaction.ConfirmPrefix), fresh);

        var outcome = await Signups(ctx).ConfirmAsync(fresh, null, null);
        Assert.Equal(ConfirmSignupResult.Confirmed, outcome.Result);
        Assert.True(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && s.Subscriber.EmailNormalised == email));
    }

    [Fact]
    public async Task APageFollowConfirmation_IsRefused_WhenThePageNoLongerAllowsOpenSignUp()
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email);
        var entry = PageConfirmationRow(email, original, notSent: false);
        var closed = new FakeSourceCheck { Open = false };

        await using var ctx = fixture.CreateContext();
        var tokensBefore = await ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == email);

        Assert.Equal(
            "The page no longer takes sign-up without sign-in. The person can sign up again.",
            await Sut(ctx, closed).RefuseAsync(entry));
        Assert.Null(await Sut(ctx, closed).RenewAsync(entry));
        Assert.Equal(tokensBefore, await ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == email));
    }

    [Fact]
    public async Task AListConfirmation_IsRefused_WhenNoPageOpensTheListToTheForm()
    {
        // The confirm page refuses a list link once its page turns sign-in on or stops offering the
        // list, so a fresh link would only be refused.
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: false);
        var closed = new FakeSourceCheck { Open = false };

        await using var ctx = fixture.CreateContext();
        var tokensBefore = await ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == email);

        Assert.Equal(
            "No published page takes sign-up to this list without sign-in now. The person can sign up again.",
            await Sut(ctx, closed).RefuseAsync(entry));
        Assert.Null(await Sut(ctx, closed).RenewAsync(entry));
        Assert.Equal(tokensBefore, await ctx.SubscriberTokens.CountAsync(t => t.Subscriber.EmailNormalised == email));
    }

    [Fact]
    public async Task AFreshListConfirmLink_KeepsThePageTheSignUpCameFrom()
    {
        // The confirm page checks that page again, so a fresh link without it would never work.
        var email = NewSignupAddress();
        var source = Guid.NewGuid();
        await using (var signupCtx = fixture.CreateContext())
        {
            await Signups(signupCtx).RequestAsync(
                email, _listKey, $"client-{Guid.NewGuid():N}", sourcePageNodeId: source);
        }
        var original = CapturedConfirmUrl(nameof(INotificationMailer.SendListConfirmationAsync));
        var entry = ListConfirmationRow(email, original, fallback: false);
        var sourceCheck = new FakeSourceCheck();

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx, sourceCheck).RefuseAsync(entry));
        Assert.Contains(source, sourceCheck.ListSourcesAsked);
        var fresh = ConfirmTokenOf((await Sut(ctx, sourceCheck).RenewAsync(entry))!);

        var hash = SubscriberTokenService.HashForLookup(fresh);
        Assert.Equal(source, (await ctx.SubscriberTokens.AsNoTracking().SingleAsync(t => t.TokenHash == hash)).PendingSourcePageNodeId);
    }

    [Fact]
    public async Task AFreshConfirmLink_CarriesTheNameTypedWithTheSignUp()
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email, new SubscriberNames("Ada", "Lovelace"));
        var entry = PageConfirmationRow(email, original, notSent: false);

        await using var ctx = fixture.CreateContext();
        var fresh = ConfirmTokenOf((await Sut(ctx).RenewAsync(entry))!);

        var preview = await Signups(ctx).PreviewConfirmAsync(fresh);
        Assert.NotNull(preview);
        Assert.Equal("Ada", preview.FirstName);
        Assert.Equal("Lovelace", preview.LastName);
    }

    // A resent confirmation records whether it went on its own token, as a first one does. A
    // repeat sign-up request then keeps a link that went, long after the short queue allowance.
    [Theory]
    [InlineData(EmailLogOutcome.Sent)]
    [InlineData(EmailLogOutcome.Failed)]
    public async Task TheOutcomeOfAResentConfirmation_IsStampedOnItsFreshToken(EmailLogOutcome outcome)
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: false);

        await using var ctx = fixture.CreateContext();
        var renewed = (await Sut(ctx).RenewAsync(entry))!;
        await Sut(ctx).RecordResendOutcomeAsync(renewed, outcome);

        await using var verify = fixture.CreateContext();
        var freshHash = SubscriberTokenService.HashForLookup(ConfirmTokenOf(renewed))!;
        var token = await verify.SubscriberTokens.SingleAsync(t => t.TokenHash == freshHash);
        if (outcome == EmailLogOutcome.Sent)
        {
            Assert.NotNull(token.EmailedAtUtc);
            Assert.Null(token.EmailFailedAtUtc);
        }
        else
        {
            Assert.Null(token.EmailedAtUtc);
            Assert.NotNull(token.EmailFailedAtUtc);
        }
    }

    [Fact]
    public async Task ASecondResendOfTheSameRow_StillCarriesTheTypedName()
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email, new SubscriberNames("Ada", "Lovelace"));
        var entry = PageConfirmationRow(email, original, notSent: false);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).RenewAsync(entry);
        var second = ConfirmTokenOf((await Sut(ctx).RenewAsync(entry))!);

        var preview = await Signups(ctx).PreviewConfirmAsync(second);
        Assert.NotNull(preview);
        Assert.Equal("Ada", preview.FirstName);
    }

    [Fact]
    public async Task AListConfirmation_WhenTheAddressAskedForTwoListsAtOnce_RenewsTheSignUpItWasFor()
    {
        var email = NewSignupAddress();
        var first = await RequestListAsync(email);
        await RequestListAsync(email, _otherListKey);
        var entry = ListConfirmationRow(email, first, fallback: false);

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var row = await ctx.SubscriberTokens.AsNoTracking()
            .SingleAsync(t => t.TokenHash == SubscriberTokenService.HashForLookup(ConfirmTokenOf(renewed)));
        Assert.Equal(_listId, row.MailingListId);
    }

    [Fact]
    public async Task AConfirmationRow_WithNoConfirmTokenId_IsRefused_AndMakesNoToken()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var tokensBefore = await TokenCountAsync(email);
        var entry = ListConfirmationRowCore(email, original, fallback: false, "News");

        await using var ctx = fixture.CreateContext();

        Assert.NotNull(await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(tokensBefore, await TokenCountAsync(email));
    }

    [Fact]
    public async Task AConfirmationRow_WhoseTokenRowIsGone_IsRefused()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: false);
        await using (var purge = fixture.CreateContext())
        {
            await purge.SubscriberTokens.Where(t => t.Id == entry.ConfirmTokenId).ExecuteDeleteAsync();
        }

        await using var ctx = fixture.CreateContext();

        Assert.NotNull(await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
    }

    // Two accounts share a mailbox and each has a pending list confirmation. One account then
    // moves to another address. A resend of the moved account's email must not renew the other
    // account's sign-up, which is the only one left at the address.
    [Fact]
    public async Task AConfirmationForAnAccountThatMovedAddress_IsRefused_NotRenewedForTheOtherSignUp()
    {
        var email = NewSignupAddress();
        var movedUrl = await RequestListAsync(email);
        var movedRow = ListConfirmationRow(email, movedUrl, fallback: false);
        await using (var move = fixture.CreateContext())
        {
            await move.Subscribers.Where(s => s.EmailNormalised == email)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.EmailNormalised, NewAddress()));
        }
        var otherUrl = await RequestListAsync(email, _otherListKey);
        var tokensBefore = await TokenCountAsync(email);

        await using var ctx = fixture.CreateContext();

        Assert.NotNull(await Sut(ctx).RefuseAsync(movedRow));
        Assert.Null(await Sut(ctx).RenewAsync(movedRow));
        Assert.Equal(tokensBefore, await TokenCountAsync(email));
        Assert.NotNull(otherUrl);
    }

    private static EmailLogRecord Confirmation(string templateKey, string email, string confirmUrl, string reference) =>
        new(EmailLogSource.Module, templateKey, email, "Confirm", null,
            new Dictionary<string, object?> { ["ConfirmUrl"] = confirmUrl }, reference, null,
            EmailLogOutcome.Sent, null, null);

    // The log row the real writer stores keeps the id of the confirm token that the email carried.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheEmailLogWriter_KeepsTheConfirmTokenId_AndAResendRowKeepsTheFreshOne(bool forList)
    {
        var email = NewSignupAddress();
        var confirmUrl = forList ? await RequestListAsync(email) : await RequestPageFollowAsync(email);
        var tokenId = ConfirmTokenIdOf(confirmUrl);
        var log = new EmailLog(
            new ServiceCollection().AddScoped<IPortalDbContext>(_ => fixture.CreateContext())
                .BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<EmailLog>.Instance);

        var templateKey = forList
            ? EmailLogTemplateKeys.ListSignupConfirmation
            : EmailLogTemplateKeys.PageFollowConfirmation;
        var reference = forList
            ? EmailLogTemplateKeys.ListSignupConfirmationReference
            : EmailLogTemplateKeys.PageFollowConfirmationReference;
        await log.RecordAsync(Confirmation(templateKey, email, confirmUrl, reference));

        await using var ctx = fixture.CreateContext();
        var stored = await ctx.EmailLogEntries.AsNoTracking().SingleAsync(e => e.Recipient == email);
        _logIds.Add(stored.Id);
        Assert.Equal(tokenId, stored.ConfirmTokenId);
        Assert.DoesNotContain(TokenAfter(confirmUrl, EmailLinkRedaction.ConfirmPrefix), stored.PersonalisationJson);

        // A resend mints a fresh token, and the row that the resend writes names that token.
        var view = (await log.GetAsync(stored.Id))!;
        var renewed = await Sut(ctx).RenewAsync(view);
        Assert.NotNull(renewed);
        var freshUrl = renewed.Personalisation.Values.Single(v => v is not null && v.Contains(EmailLinkRedaction.ConfirmPrefix))!;
        await log.RecordAsync(Confirmation(templateKey, email, freshUrl, reference));
        var rows = await ctx.EmailLogEntries.AsNoTracking().Where(e => e.Recipient == email).ToListAsync();
        _logIds.AddRange(rows.Select(r => r.Id));
        var freshId = ConfirmTokenIdOf(freshUrl);
        Assert.Contains(rows, r => r.ConfirmTokenId == freshId);
        Assert.NotEqual(tokenId, freshId);
    }

    [Fact]
    public async Task AFallbackListConfirmation_NamesItsList_SoTwoSignUpsAtOnceAreToldApart()
    {
        var email = NewSignupAddress();
        var first = await RequestListAsync(email);
        await RequestListAsync(email, _otherListKey);
        var entry = ListConfirmationRow(email, first, fallback: true, listName: "News");

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var fresh = ConfirmTokenOf(renewed);
        var row = await ctx.SubscriberTokens.AsNoTracking()
            .SingleAsync(t => t.TokenHash == SubscriberTokenService.HashForLookup(fresh));
        Assert.Equal(_listId, row.MailingListId);
    }

    [Fact]
    public async Task AConfirmationForAnAddressThatHasConfirmed_IsRefused_AndMakesNoToken()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        await using (var confirmCtx = fixture.CreateContext())
        {
            await Signups(confirmCtx).ConfirmAsync(TokenAfter(original, EmailLinkRedaction.ConfirmPrefix), null, null);
        }
        var tokensBefore = await TokenCountAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: false);

        await using var ctx = fixture.CreateContext();

        Assert.Equal(
            "This address has already confirmed. There is nothing to resend.", await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(tokensBefore, await TokenCountAsync(email));
    }

    // A failed send leaves the sign-up waiting, so the admin can still resend it from the log.
    [Fact]
    public async Task AConfirmationWhoseSendFailed_IsStillRenewed_WithTheTypedName()
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email, new SubscriberNames("Ada", "Lovelace"));
        var entry = PageConfirmationRow(email, original, notSent: false);
        await using (var failCtx = fixture.CreateContext())
        {
            await new SignupConfirmationGate(failCtx).RecordNotSentAsync(new SignupConfirmationEmail
            {
                Kind = SignupConfirmationKind.Page, Email = email, Title = "Renew page", ConfirmUrl = original,
                Target = "page", TokenHash = SubscriberTokenService.HashForLookup(original.Split('/').Last())!
            }, CancellationToken.None);
        }

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var fresh = ConfirmTokenOf((await Sut(ctx).RenewAsync(entry))!);

        var preview = await Signups(ctx).PreviewConfirmAsync(fresh);
        Assert.NotNull(preview);
        Assert.Equal("Ada", preview.FirstName);
    }

    [Fact]
    public async Task AConfirmationWhoseSignUpWasDeleted_IsRefused_AndMakesNoToken()
    {
        var email = NewSignupAddress();
        var original = await RequestPageFollowAsync(email);
        var entry = PageConfirmationRow(email, original, notSent: false);
        await using (var purgeCtx = fixture.CreateContext())
        {
            await purgeCtx.Subscribers.Where(s => s.EmailNormalised == email).ExecuteDeleteAsync();
        }

        await using var ctx = fixture.CreateContext();

        Assert.Equal(
            "The sign-up no longer exists. The person can sign up again.", await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(0, await TokenCountAsync(email));
    }

    [Fact]
    public async Task AListConfirmation_ForAClosedList_IsRefused()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: true);
        await using (var closeCtx = fixture.CreateContext())
        {
            await closeCtx.MailingLists.Where(l => l.Id == _listId)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.IsActive, false));
        }

        await using var ctx = fixture.CreateContext();

        Assert.Equal(
            "The sign-up no longer exists. The person can sign up again.", await Sut(ctx).RefuseAsync(entry));
    }

    // --- Welcome: fresh links for the page the person started to follow ---

    private static EmailLogEntryView WelcomeRow(string email, string oldToken, bool notSent) =>
        notSent
            ? Stored(email, EmailLogTemplateKeys.PageFollowWelcomeReference, body: "",
                unsubscribeUrl: $"{Host}/notifications/unsubscribe/{oldToken}",
                templateKey: EmailLogTemplateKeys.PageFollowWelcome,
                personalisation: new Dictionary<string, string?>
                {
                    ["PageTitle"] = "Renew page", ["PageUrl"] = $"{Host}/renew",
                    ["UnsubscribeUrl"] = $"{Host}/notifications/unsubscribe/{oldToken}"
                })
            : Stored(email, EmailLogTemplateKeys.PageFollowWelcomeReference,
                $"[Stop]({Host}/notifications/unsubscribe/{oldToken})", $"{Host}/notifications/unsubscribe/{oldToken}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWelcomeEmail_GetsAFreshUnsubscribeLink_ThatIsALiveToken(bool notSent)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var entry = WelcomeRow(email, old, notSent);

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(renewed.UnsubscribeUrl));
        var fresh = TokenAfter(renewed.UnsubscribeUrl!, EmailLinkRedaction.UnsubscribePrefix);
        Assert.NotEqual(old, fresh);
        Assert.All(renewed.Personalisation.Values, v => Assert.False(EmailLinkRedaction.HoldsMaskedLink(v)));
        await AssertLiveAsync(fresh, subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        Assert.Equal(2, await TokenCountAsync(subscriberId));
    }

    [Fact]
    public async Task AWelcomeEmail_IsForTheNewFollow_NotForAPageWhosePageChangeTokenIsNewer()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        await using (var setup = fixture.CreateContext())
        {
            // An older follow of another page, whose page-change email minted a token after the welcome.
            setup.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _otherPageId,
                CreatedAtUtc = DateTime.UtcNow.AddDays(-30)
            });
            await setup.SaveChangesAsync();
        }
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _otherPageId);
        var entry = WelcomeRow(email, old, notSent: false);

        await using var ctx = fixture.CreateContext();
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var fresh = TokenAfter(renewed.UnsubscribeUrl!, EmailLinkRedaction.UnsubscribePrefix);
        await AssertLiveAsync(fresh, subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
    }

    [Fact]
    public async Task AWelcomeEmail_WhenTheAddressStartedTwoFollowsAtOnce_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        await using (var setup = fixture.CreateContext())
        {
            setup.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _otherPageId, CreatedAtUtc = DateTime.UtcNow
            });
            await setup.SaveChangesAsync();
        }
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var entry = WelcomeRow(email, old, notSent: false);

        await using var ctx = fixture.CreateContext();

        Assert.Contains("more than one", await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(1, await TokenCountAsync(subscriberId));
    }

    private readonly List<Guid> _logIds = [];

    private async Task BackdateFollowAsync(Guid subscriberId, TimeSpan age)
    {
        await using var ctx = fixture.CreateContext();
        var at = DateTime.UtcNow - age;
        await ctx.PageSubscriptions.Where(s => s.SubscriberId == subscriberId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedAtUtc, at));
    }

    // Stores a row as the log would, so a resend row can name it as its original.
    private async Task<EmailLogEntryView> StoreAsync(EmailLogEntryView row, Guid? resendOfId = null)
    {
        _logIds.Add(row.Id);
        await using var ctx = fixture.CreateContext();
        ctx.EmailLogEntries.Add(new EmailLogEntry
        {
            Id = row.Id, CreatedAtUtc = row.CreatedAtUtc, Source = row.Source.ToString(),
            TemplateKey = row.TemplateKey, Recipient = row.Recipient, Subject = row.Subject,
            ClientReference = row.ClientReference, Outcome = row.Outcome.ToString(), ResendOfId = resendOfId
        });
        await ctx.SaveChangesAsync();
        return row with { ResendOfId = resendOfId };
    }

    [Fact]
    public async Task AResentWelcomeEmail_ResentAfterAnHour_StillRenewsItsLinks()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        await BackdateFollowAsync(subscriberId, TimeSpan.FromHours(5));
        var original = await StoreAsync(WelcomeRow(email, old, notSent: false) with
        {
            CreatedAtUtc = DateTime.UtcNow - TimeSpan.FromHours(5)
        });
        var firstResend = await StoreAsync(
            WelcomeRow(email, old, notSent: false) with { CreatedAtUtc = DateTime.UtcNow - TimeSpan.FromHours(3) },
            original.Id);
        var secondResend = await StoreAsync(WelcomeRow(email, old, notSent: false), firstResend.Id);

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(secondResend));
        var renewed = await Sut(ctx).RenewAsync(secondResend);

        Assert.NotNull(renewed);
        var fresh = TokenAfter(renewed.UnsubscribeUrl!, EmailLinkRedaction.UnsubscribePrefix);
        await AssertLiveAsync(fresh, subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AResentConfirmationEmail_ResentAfterTheWindow_StillRenewsItsLink(bool forList)
    {
        var email = NewSignupAddress();
        var confirmUrl = forList ? await RequestListAsync(email) : await RequestPageFollowAsync(email);
        var firstSent = DateTime.UtcNow - TimeSpan.FromHours(5);
        await using (var backdate = fixture.CreateContext())
        {
            await backdate.SubscriberTokens.Where(t => t.Subscriber.EmailNormalised == email)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedAtUtc, firstSent));
        }
        var original = await StoreAsync((forList
            ? ListConfirmationRow(email, confirmUrl, fallback: false)
            : PageConfirmationRow(email, confirmUrl, notSent: false)) with { CreatedAtUtc = firstSent });
        var resend = await StoreAsync(
            forList
                ? ListConfirmationRow(email, confirmUrl, fallback: false)
                : PageConfirmationRow(email, confirmUrl, notSent: false),
            original.Id);

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(resend));
        var renewed = await Sut(ctx).RenewAsync(resend);

        Assert.NotNull(renewed);
        Assert.False(EmailLinkRedaction.HoldsMaskedLink(ConfirmTokenOf(renewed)));
    }

    [Fact]
    public async Task AResentWelcomeEmail_WhoseOriginalWasDeleted_IsStillRefusedWhenTheFollowIsOld()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        await BackdateFollowAsync(subscriberId, TimeSpan.FromHours(5));
        var resend = WelcomeRow(email, old, notSent: false) with { ResendOfId = null };

        await using var ctx = fixture.CreateContext();

        Assert.Contains("no longer follows", await Sut(ctx).RefuseAsync(resend));
        Assert.Null(await Sut(ctx).RenewAsync(resend));
    }

    [Fact]
    public async Task AFallbackWelcomeEmail_ForAPageRetitledSinceTheSend_IsMatchedByItsPageAddress()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        string path;
        await using (var lookup = fixture.CreateContext())
        {
            path = await lookup.PageNodes.Where(p => p.Id == _pageId).Select(p => p.Path).SingleAsync();
        }
        var entry = Stored(email, EmailLogTemplateKeys.PageFollowWelcomeReference, body: "",
            unsubscribeUrl: $"{Host}/notifications/unsubscribe/{old}",
            templateKey: EmailLogTemplateKeys.PageFollowWelcome,
            personalisation: new Dictionary<string, string?>
            {
                ["PageTitle"] = "Title before the rename", ["PageUrl"] = $"{Host}/{path}",
                ["UnsubscribeUrl"] = $"{Host}/notifications/unsubscribe/{old}"
            });

        await using var ctx = fixture.CreateContext();
        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        var renewed = await Sut(ctx).RenewAsync(entry);

        Assert.NotNull(renewed);
        var fresh = TokenAfter(renewed.UnsubscribeUrl!, EmailLinkRedaction.UnsubscribePrefix);
        await AssertLiveAsync(fresh, subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
    }

    [Fact]
    public async Task AFallbackListConfirmation_ForAListRenamedSinceTheSend_IsStillRenewed_BecauseTheTokenNamesTheList()
    {
        var email = NewSignupAddress();
        var original = await RequestListAsync(email);
        var entry = ListConfirmationRow(email, original, fallback: true, listName: "Name before the rename");

        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        Assert.NotNull(await Sut(ctx).RenewAsync(entry));
    }

    [Fact]
    public async Task AWelcomeEmail_ToAPersonWhoStoppedFollowing_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, signedIn: true);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        await using (var unfollowCtx = fixture.CreateContext())
        {
            await unfollowCtx.PageSubscriptions.Where(s => s.SubscriberId == subscriberId).ExecuteDeleteAsync();
        }
        var entry = WelcomeRow(email, old, notSent: false);

        await using var ctx = fixture.CreateContext();

        Assert.Contains("no longer follows", await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(1, await TokenCountAsync(subscriberId));
    }
    [Fact]
    public async Task APageChangeEmail_ToAPersonWhoStoppedFollowing_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: false);
        var sendId = await AddSendAsync();
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{AnyToken})", $"{Host}/notifications/unsubscribe/{AnyToken}");

        await using var ctx = fixture.CreateContext();

        Assert.Contains("no longer follows", await Sut(ctx).RefuseAsync(entry));
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(0, await TokenCountAsync(subscriberId));
    }

    [Fact]
    public async Task APageChangeEmail_ToAnAddressTwoFollowersShare_IsRefused()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email);
        await AddSubscriberAsync(email, signedIn: true);
        var sendId = await AddSendAsync();
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{AnyToken})", $"{Host}/notifications/unsubscribe/{AnyToken}");

        await using var ctx = fixture.CreateContext();

        Assert.Contains("More than one", await Sut(ctx).RefuseAsync(entry));
    }

    [Fact]
    public async Task AnEmailWithNoMaskedLink_IsAllowed_AndKeptAsItIs()
    {
        var email = NewAddress();
        var entry = Stored(email, "test-send", "Plain words and a link to https://x.test/page", unsubscribeUrl: null);

        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(entry));
        Assert.Same(entry, await Sut(ctx).RenewAsync(entry));
    }

    private async Task<bool> IsRevokedAsync(string token)
    {
        await using var ctx = fixture.CreateContext();
        var hash = SubscriberTokenService.HashForLookup(token);
        return await ctx.SubscriberTokens.Where(t => t.TokenHash == hash)
            .Select(t => t.RevokedAtUtc != null).SingleAsync();
    }

    [Fact]
    public async Task AResentPageChangeEmail_ThatWent_EndsTheEarlierPreferencesLinks_ButNotANewerOne()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var oldManage = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications/preferences/{oldManage}).", unsubscribeUrl: null);

        await using var ctx = fixture.CreateContext();
        await Task.Delay(30);
        var renewed = await Sut(ctx).RenewAsync(entry);
        Assert.NotNull(renewed);
        var fresh = TokenAfter(renewed.Personalisation["body"]!, EmailLinkRedaction.PreferencesPrefix);
        await Task.Delay(30);
        var newer = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);

        await Sut(ctx).RecordResendOutcomeAsync(renewed, EmailLogOutcome.Sent);

        Assert.True(await IsRevokedAsync(oldManage));
        Assert.False(await IsRevokedAsync(fresh));
        Assert.False(await IsRevokedAsync(newer));
    }

    [Theory]
    [InlineData(EmailLogOutcome.NotSent)]
    [InlineData(EmailLogOutcome.Failed)]
    public async Task AResentPageChangeEmail_ThatDidNotGo_LeavesTheEarlierPreferencesLinksWorking(
        EmailLogOutcome outcome)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var oldManage = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var entry = Stored(email, sendId.ToString(),
            $"[Manage]({Host}/notifications/preferences/{oldManage}).", unsubscribeUrl: null);

        await using var ctx = fixture.CreateContext();
        await Task.Delay(30);
        var renewed = await Sut(ctx).RenewAsync(entry);
        Assert.NotNull(renewed);

        await Sut(ctx).RecordResendOutcomeAsync(renewed, outcome);

        Assert.False(await IsRevokedAsync(oldManage));
    }

    [Fact]
    public async Task AResentPageChangeEmail_WithNoPreferencesLink_EndsNoEarlierLink()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var sendId = await AddSendAsync();
        var earlier = await MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var oldUnsubscribe = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var entry = Stored(email, sendId.ToString(),
            $"[stop]({Host}/notifications/unsubscribe/{oldUnsubscribe}).",
            $"{Host}/notifications/unsubscribe/{oldUnsubscribe}");

        await using var ctx = fixture.CreateContext();
        await Task.Delay(30);
        var renewed = await Sut(ctx).RenewAsync(entry);
        Assert.NotNull(renewed);

        await Sut(ctx).RecordResendOutcomeAsync(renewed, EmailLogOutcome.Sent);

        Assert.False(await IsRevokedAsync(earlier));
    }
}

