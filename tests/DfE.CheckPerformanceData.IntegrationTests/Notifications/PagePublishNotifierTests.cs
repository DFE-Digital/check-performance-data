using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Publishing and telling people, as one decision. The properties worth pinning: an ordinary
/// publish never notifies, the editor approves a number rather than a button, and a send with no
/// words to say is refused rather than quietly publishing.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PagePublishNotifierTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _templateId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"notify-{slug}", Title = "Exclusions guidance",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = IPagePublishNotifier.PageChangedTemplateKey,
            Name = "Page changed", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _pageNodes.GetNodeByIdAsync(_pageId).Returns(new PageNodeDto
        {
            Id = _pageId, Segment = slug, Path = $"notify-{slug}",
            Title = "Exclusions guidance", PageType = "content"
        });
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "notify-1" });
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private static readonly IOptions<NotifySettings> NoLinkBase =
        Options.Create(new NotifySettings { ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString() });

    private PagePublishNotifier Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        new(ctx, _pageNodes, new EmailTemplateService(ctx), new NotificationOutbox(ctx), _mailer, NoLinkBase);

    private async Task PublishTemplateAsync(string subject = "{{PageTitle}} has changed")
    {
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(
            _templateId, subject, "We updated {{PageTitle}}. {{UnsubscribeUrl}}", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");
    }

    private async Task AddWatchersAsync(int count)
    {
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            _subscriberIds.Add(id);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"{id:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId,
                CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
    }

    private async Task<Guid> AddWatcherAsync(string email)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // ── CountRecipientsAsync ────────────────────────────────────────────────

    [Fact]
    public async Task CountRecipients_ExcludesSuppressedFollowers()
    {
        await AddWatchersAsync(2);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == _subscriberIds[0])
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }
        await using var readCtx = fixture.CreateContext();

        var count = await Sut(readCtx).CountRecipientsAsync(_pageId);

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task CountRecipients_ExcludesAFollowerSharingAnAddressWithASuppressedRow()
    {
        // Matches what the outbox will actually write rows for: the button must promise the number
        // of people who will really be emailed, address suppression included.
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        await AddWatcherAsync(sharedEmail);
        var suppressedId = Guid.NewGuid();
        _subscriberIds.Add(suppressedId);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = suppressedId, UserSub = null, EmailNormalised = sharedEmail, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
            });
            await seed.SaveChangesAsync();
        }
        await AddWatcherAsync($"{Guid.NewGuid():N}@school.test");
        await using var readCtx = fixture.CreateContext();

        var count = await Sut(readCtx).CountRecipientsAsync(_pageId);

        Assert.Equal(1, count);
    }

    // ── Preview ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Preview_ReportsTheAudienceAndTheResolvedSubject()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Equal(3, preview!.WatcherCount);
        Assert.Equal("Exclusions guidance has changed", preview.Subject);
        Assert.Equal("Page changed", preview.TemplateName);
        Assert.NotNull(preview.TemplateVersionId);
    }

    [Fact]
    public async Task Preview_QueuesNothingAndPublishesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).PreviewAsync(_pageId);

        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
    }

    // ── Publish and notify ──────────────────────────────────────────────────

    [Fact]
    public async Task PublishAndNotify_PublishesAndQueuesOneRowPerWatcher()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId, approvedCount: 3, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "editor");
        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(3, send.RecipientCount);
        Assert.Equal("Exclusions guidance has changed", send.Subject);
    }

    [Fact]
    public async Task PublishAndNotify_RecordsTheTemplateVersionActuallyUsed()
    {
        // So the audit survives a later reword: "what did we actually say to these people?".
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        await Sut(ctx).PublishAndNotifyAsync(_pageId, 1, "editor");

        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(preview!.TemplateVersionId, send.EmailTemplateVersionId);
    }

    [Fact]
    public async Task PublishAndNotify_WithNoPublishedTemplate_PublishesNothing()
    {
        // An editor who pressed "publish and notify" and got a silent publish would reasonably
        // believe the emails went out.
        await AddWatchersAsync(2);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId, 2, "editor");

        Assert.Equal(PublishAndNotifyResult.NoTemplate, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_ForAnUnknownPage_IsRefused()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Equal(PublishAndNotifyResult.NoSuchPage,
            await Sut(ctx).PublishAndNotifyAsync(Guid.NewGuid(), 0, "editor"));
    }

    // ── Count drift ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ALargeDriftInTheAudience_RefusesTheSend()
    {
        // The editor approved a number, not a button. "I was told 40 and it went to 900" is the
        // complaint this exists to prevent.
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId, approvedCount: 900, "editor");

        Assert.Equal(PublishAndNotifyResult.CountDrifted, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task ASmallDriftIsTolerated_SoOneNewSubscriberDoesNotBlockTheSend()
    {
        // Somebody subscribing while the confirmation page is open is normal. Refusing for that
        // would make the guard an obstacle rather than a safeguard.
        await AddWatchersAsync(4);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId, approvedCount: 3, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
    }

    // ── Send me a copy ──────────────────────────────────────────────────────

    [Fact]
    public async Task SendMeACopy_SendsExactlyOneEmail_AndPublishesNothing()
    {
        await AddWatchersAsync(5);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test"));

        await _mailer.Received(1).SendRenderedAsync(
            "editor@school.test", Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task SendMeACopy_CarriesNoUnsubscribeLink()
    {
        // It is a proof for the person about to authorise a send, not a subscription email. A
        // working unsubscribe link would let an editor unsubscribe themselves from something they
        // never joined.
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test");

        // Matcher rather than a literal null: NSubstitute cannot mix the two across parameters of
        // the same type.
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<string?>(u => u == null), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendMeACopy_MarksTheSubjectAsAPreview()
    {
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test");

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            Arg.Is<string>(s => s.StartsWith("[Preview]", StringComparison.Ordinal)),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }
}
