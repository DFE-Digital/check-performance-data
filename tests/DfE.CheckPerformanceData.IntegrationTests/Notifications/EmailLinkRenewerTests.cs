using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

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
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = Guid.NewGuid().ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"renew-{slug}", Title = "Renew page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private static EmailLinkRenewer Sut(PortalDbContext ctx) => new(ctx, new SubscriberTokenService(ctx));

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
        return await new SubscriberTokenService(ctx).MintAsync(subscriberId, scope, pageId);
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

    [Theory]
    [InlineData(EmailLogTemplateKeys.ListSignupConfirmationReference)]
    [InlineData(EmailLogTemplateKeys.PageFollowConfirmationReference)]
    public async Task AConfirmationEmail_IsRefused_AndTellsTheAdminWhatToDo(string clientReference)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: false);
        var entry = Stored(email, clientReference,
            $"[Confirm your email address]({Host}/notifications/confirm/{AnyToken})", unsubscribeUrl: null);

        await using var ctx = fixture.CreateContext();
        var refusal = await Sut(ctx).RefuseAsync(entry);

        Assert.NotNull(refusal);
        Assert.Contains("sign up again", refusal);
        Assert.Null(await Sut(ctx).RenewAsync(entry));
        Assert.Equal(0, await TokenCountAsync(subscriberId));
    }

    [Fact]
    public async Task AFallbackListConfirmation_IsRefused()
    {
        var email = NewAddress();
        var entry = Stored(email, EmailLogTemplateKeys.ListSignupConfirmationReference, body: "", unsubscribeUrl: null,
            templateKey: EmailLogTemplateKeys.ListSignupConfirmation,
            personalisation: new Dictionary<string, string?>
            {
                ["list name"] = "News", ["confirm url"] = $"{Host}/notifications/confirm/{AnyToken}"
            });

        await using var ctx = fixture.CreateContext();

        Assert.Contains("sign up again", await Sut(ctx).RefuseAsync(entry));
    }

    [Fact]
    public async Task AWelcomeEmail_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email);
        var old = await MintAsync(subscriberId, SubscriberTokenScope.UnsubscribePage, _pageId);
        var entry = Stored(email, "page-follow-welcome",
            $"[Stop]({Host}/notifications/unsubscribe/{old})", $"{Host}/notifications/unsubscribe/{old}");

        await using var ctx = fixture.CreateContext();

        Assert.NotNull(await Sut(ctx).RefuseAsync(entry));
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
}
