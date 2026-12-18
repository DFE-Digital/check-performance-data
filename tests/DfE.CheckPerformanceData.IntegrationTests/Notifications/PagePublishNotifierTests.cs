using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Publishing and telling people, as one decision. The properties worth pinning: an ordinary
/// publish never notifies, the editor approves a number rather than a button, and a send with no
/// words to say is refused rather than quietly publishing.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class PagePublishNotifierTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _templateId = Guid.NewGuid();
    private readonly string _pageNodeSlug = Guid.NewGuid().ToString("N")[..12];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _ruleIds = [];
    private readonly List<Guid> _scopedTemplateIds = [];
    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();

    private TestSendRateLimits TestSendLimits => new(
        _rateLimiter, new NotificationAbuseSettings(), new NotificationHostEnvironment("test-env", false));
    private List<Guid> _disabledRuleIds = [];

    private string PagePath => $"notify-{_pageNodeSlug}";

    public async Task InitializeAsync()
    {
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = _pageNodeSlug, Path = PagePath, Title = "Exclusions guidance",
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
            Id = _pageId, Segment = _pageNodeSlug, Path = PagePath,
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

        if (_disabledRuleIds.Count > 0)
        {
            await ctx.NotificationRules.Where(r => _disabledRuleIds.Contains(r.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsEnabled, true));
        }

        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.NotificationRules.Where(r => _ruleIds.Contains(r.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _templateId || _scopedTemplateIds.Contains(v.EmailTemplateId))
            .ExecuteDeleteAsync();
        await ctx.EmailTemplates
            .Where(t => t.Id == _templateId || _scopedTemplateIds.Contains(t.Id))
            .ExecuteDeleteAsync();
        await ctx.PageNodeVersions.Where(v => v.PageNodeId == _pageId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // Disables every currently-enabled PagePublished rule (including the seeded one), so a test can
    // exercise "no rule covers this page". Restored in DisposeAsync, which runs even on failure.
    private async Task DisableAllEnabledRulesAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.NotificationRules
            .Where(r => r.Trigger == EmailTemplateTriggers.PagePublished && r.IsEnabled)
            .Select(r => r.Id).ToListAsync();
        await ctx.NotificationRules.Where(r => ids.Contains(r.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsEnabled, false));
        _disabledRuleIds = ids;
    }

    private static readonly IOptions<NotifySettings> NoLinkBase =
        Options.Create(new NotifySettings { ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString() });

    private PagePublishNotifier Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
    {
        var templates = new EmailTemplateService(ctx);
        return new(ctx, _pageNodes, templates, new NotificationOutbox(ctx), _mailer, NoLinkBase,
            new NotificationRuleService(ctx, templates), TestSendLimits, new Fixtures.StubSettingService());
    }

    private PagePublishNotifier Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        ISettingService settings, ILogger<PagePublishNotifier>? logger = null)
    {
        var templates = new EmailTemplateService(ctx);
        return new(ctx, _pageNodes, templates, new NotificationOutbox(ctx), _mailer, NoLinkBase,
            new NotificationRuleService(ctx, templates), TestSendLimits, settings, logger);
    }

    // Confirms with the page version the substitute page service gives now. These tests check
    // the other guards. PagePublishNotifierTargetVersionTests checks the page version guard.
    private async Task<PublishAndNotifyResult> PublishAtCurrentTargetAsync(
        PagePublishNotifier sut, Guid pageNodeId, int approvedCount, string? approvedRuleKey,
        Guid? approvedTemplateVersionId, string? userId, bool overrideCeiling = false) =>
        (await sut.PublishAndNotifyAsync(pageNodeId,
            new PublishAndNotifyApproval(approvedCount, approvedRuleKey, approvedTemplateVersionId,
                (await _pageNodes.GetPublishTargetAsync(pageNodeId))?.VersionId, overrideCeiling,
                (await _pageNodes.GetPublishTargetAsync(pageNodeId))?.MinorVersion),
            userId)).Result;

    // Captures warning-level messages so the volume guard's logging can be asserted rather than
    // taken on trust.
    private sealed class CapturingLogger : ILogger<PagePublishNotifier>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    private async Task PublishTemplateAsync(string subject = "{{PageTitle}} has changed")
    {
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(
            _templateId, subject, "We updated {{PageTitle}}. [link]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");
    }

    // A rule scoped exactly to this page's own path, so it is strictly more specific than the
    // seeded site-wide rule and wins resolution. Its template and the rule row are both cleaned up
    // in DisposeAsync.
    private async Task<Guid> AddScopedRuleAsync(string scopePath, string subject)
    {
        var templateId = Guid.NewGuid();
        _scopedTemplateIds.Add(templateId);
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = templateId, Key = $"rt-{templateId:N}"[..20], Name = "Scoped template",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(templateId, "admin");
        await templates.SaveDraftAsync(
            templateId, subject, "{{PageTitle}} changed. [Unsubscribe]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(templateId, "admin");

        var templateKey = (await templates.GetDetailAsync(templateId))!.Summary.Key;
        var rules = new NotificationRuleService(ctx, templates);
        var result = await rules.CreateAsync(
            new NotificationRuleInput
            {
                Name = "Scoped rule", ScopePathPrefix = scopePath, EmailTemplateKey = templateKey, IsEnabled = true
            },
            "admin");
        _ruleIds.Add(result.Id!.Value);

        return templateId;
    }

    // Polls pg_stat_activity until a backend is genuinely waiting on a lock over notification_sends,
    // rather than trusting a fixed delay to mean the notifier has reached its blocked read. Bounded,
    // and gives up early if the notifier finishes without blocking, so a regression fails the test
    // instead of hanging it.
    private async Task WaitUntilBlockedOnSendsTableAsync(Task notifier)
    {
        for (var i = 0; i < 200 && !notifier.IsCompleted; i++)
        {
            await using var pollConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await pollConnection.OpenAsync();
            await using var poll = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%notification_sends%'",
                pollConnection);
            if ((long)(await poll.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.Fail("The notifier never blocked on notification_sends");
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

    [Fact]
    public async Task Preview_NamesTheRuleThatApplies()
    {
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Equal("page-change", preview!.RuleKey);
        Assert.Equal("Page change", preview.RuleName);
    }

    [Fact]
    public async Task Preview_UsesTheTemplateOfTheMostSpecificRule()
    {
        await PublishTemplateAsync();
        await AddScopedRuleAsync(PagePath, "Scoped {{PageTitle}}");
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Equal("Scoped Exclusions guidance", preview!.Subject);
    }

    [Fact]
    public async Task Preview_WithNoApplicableRule_ReportsTheCountButNoWords()
    {
        await AddWatchersAsync(2);
        await DisableAllEnabledRulesAsync();
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Null(preview!.RuleKey);
        Assert.Null(preview.Subject);
        Assert.Null(preview.TemplateVersionId);
        Assert.Equal(2, preview.WatcherCount);
    }

    // ── Publish and notify ──────────────────────────────────────────────────

    [Fact]
    public async Task PublishAndNotify_PublishesAndQueuesOneRowPerWatcher()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approvedCount: 3, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "editor");
        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(3, send.RecipientCount);
        Assert.Equal("Exclusions guidance has changed", send.Subject);
    }

    // The send records the sign-in id of the admin who approved it, as a cancel or a retry of
    // the same send does. The page version keeps the editor's name, as other page edits do.
    [Fact]
    public async Task PublishAndNotify_RecordsTheApproversSignInIdOnTheSend()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);
        var target = await _pageNodes.GetPublishTargetAsync(_pageId);

        var result = await Sut(ctx).PublishAndNotifyAsync(_pageId,
            new PublishAndNotifyApproval(1, preview!.RuleKey, preview.TemplateVersionId, target?.VersionId,
                TargetMinorVersion: target?.MinorVersion, ApprovedBy: "sign-in-id-1"),
            "Editor Name");

        Assert.Equal(PublishAndNotifyResult.Published, result.Result);
        Assert.Equal(1, result.QueuedCount);
        await _pageNodes.Received(1).PublishDraftAsync(_pageId, "Editor Name");
        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal("sign-in-id-1", send.CreatedBy);
    }

    // The words the editor sees name the version that goes live, so they can check it is the one
    // they meant before anybody is emailed.
    [Fact]
    public async Task Preview_NamesTheVersionThatWillGoLive()
    {
        await PublishTemplateAsync();
        _pageNodes.GetPublishTargetAsync(_pageId).Returns(new PageNodeVersionDto
        {
            Id = Guid.NewGuid(), VersionId = 7, MinorVersion = 2, Content = "{}"
        });
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Equal(7, preview!.TargetVersion);
        Assert.Equal(2, preview.TargetMinorVersion);
    }

    // The whole decision is one transaction. A failure after the page went live and the send was
    // written leaves neither behind. The page service and the outbox are the real ones, so what is
    // rolled back is real rows: the outbox throws only once it has written its own.
    [Fact]
    public async Task PublishAndNotify_WhenQueuingFails_RollsBack_PageStaysUnpublished_AndNoRowsRemain()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var realPages = new PageNodeService(new PageNodeRepository(ctx));
        await realPages.SaveWorkingContentAsync(
            _pageId, "{\"kind\":\"root\",\"children\":[\"draft\"]}", "draft", "editor");
        Assert.False(await realPages.IsPublishedAsync(_pageId));

        var realOutbox = new NotificationOutbox(ctx);
        Guid? writtenSendId = null;
        var outbox = Substitute.For<INotificationOutbox>();
        outbox.EnqueuePageChangeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<bool>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns<Task<Guid?>>(async call =>
            {
                writtenSendId = await realOutbox.EnqueuePageChangeAsync(
                    call.ArgAt<Guid>(0), call.ArgAt<string>(1), call.ArgAt<Guid?>(2), call.ArgAt<string?>(3),
                    call.ArgAt<string?>(4), call.ArgAt<bool>(5), call.ArgAt<Guid?>(6), call.ArgAt<CancellationToken>(7));
                throw new InvalidOperationException("forced failure after the send was written");
            });
        var templates = new EmailTemplateService(ctx);
        var sut = new PagePublishNotifier(ctx, realPages, templates, outbox, _mailer, NoLinkBase,
            new NotificationRuleService(ctx, templates), TestSendLimits, new Fixtures.StubSettingService());
        var preview = await sut.PreviewAsync(_pageId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.PublishAndNotifyAsync(_pageId,
                new PublishAndNotifyApproval(2, preview!.RuleKey, preview.TemplateVersionId, preview.TargetVersion,
                    TargetMinorVersion: preview.TargetMinorVersion),
                "editor"));

        // The outbox wrote a send and its rows inside the transaction. Look for that send by its id.
        Assert.NotNull(writtenSendId);
        await using var check = fixture.CreateContext();
        Assert.False(await new PageNodeService(new PageNodeRepository(check)).IsPublishedAsync(_pageId));
        Assert.Empty(await check.NotificationSends.Where(s => s.PageNodeId == _pageId).ToListAsync());
        Assert.False(await check.NotificationSends.AnyAsync(s => s.Id == writtenSendId));
        Assert.Empty(await check.NotificationSendRecipients
            .Where(r => r.NotificationSendId == writtenSendId).ToListAsync());
    }

    [Fact]
    public async Task PublishAndNotify_RecordsThePageVersionItAnnounced()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        var versionId = Guid.NewGuid();
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(versionId);
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 1, preview!.RuleKey, preview.TemplateVersionId, "editor");

        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(versionId, send.PageNodeVersionId);
    }

    [Fact]
    public async Task PublishAndNotify_SubmittedTwiceForTheSameVersion_QueuesOneSend()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(Guid.NewGuid());
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var first = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 3, preview!.RuleKey, preview.TemplateVersionId, "editor");
        await using var ctx2 = fixture.CreateContext();
        var second = await PublishAtCurrentTargetAsync(Sut(ctx2), _pageId, 3, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, first);
        Assert.Equal(PublishAndNotifyResult.AlreadyAnnounced, second);
        await using var check = fixture.CreateContext();
        Assert.Equal(1, await check.NotificationSends.CountAsync(s => s.PageNodeId == _pageId));
        Assert.Equal(3, await check.NotificationSendRecipients
            .CountAsync(r => r.NotificationSend.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_SubmittedTwiceAtOnce_QueuesOneSend()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(Guid.NewGuid());
        PublishAndNotifyPreview preview;
        await using (var p = fixture.CreateContext()) preview = (await Sut(p).PreviewAsync(_pageId))!;

        async Task<PublishAndNotifyResult> SubmitAsync()
        {
            await using var ctx = fixture.CreateContext();
            return await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 3, preview.RuleKey, preview.TemplateVersionId, "editor");
        }

        var results = await Task.WhenAll(SubmitAsync(), SubmitAsync());

        Assert.Single(results, r => r == PublishAndNotifyResult.Published);
        Assert.Single(results, r => r == PublishAndNotifyResult.AlreadyAnnounced);
        await using var check = fixture.CreateContext();
        Assert.Equal(1, await check.NotificationSends.CountAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_AfterTheEarlierSendWasStopped_QueuesANewSend()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(Guid.NewGuid());
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);
        await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, preview!.RuleKey, preview.TemplateVersionId, "editor");
        await ctx.NotificationSends.Where(s => s.PageNodeId == _pageId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow));

        await using var ctx2 = fixture.CreateContext();
        var again = await PublishAtCurrentTargetAsync(Sut(ctx2), _pageId, 2, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, again);
        Assert.Equal(2, await ctx2.NotificationSends.CountAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_ANewerVersion_IsAnnouncedAgain()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        _pageNodes.PublishDraftAsync(_pageId, Arg.Any<string?>()).Returns(Guid.NewGuid(), Guid.NewGuid());
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);
        await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, preview!.RuleKey, preview.TemplateVersionId, "editor");

        await using var ctx2 = fixture.CreateContext();
        var again = await PublishAtCurrentTargetAsync(Sut(ctx2), _pageId, 2, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, again);
    }

    [Fact]
    public async Task PublishAndNotify_RecordsTheTemplateVersionActuallyUsed()
    {
        // So the audit survives a later reword: "what did we actually say to these people?".
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 1, preview!.RuleKey, preview.TemplateVersionId, "editor");

        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(preview!.TemplateVersionId, send.EmailTemplateVersionId);
    }

    [Fact]
    public async Task PublishAndNotify_RecordsTheRuleKeyOnTheSend()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 1, preview!.RuleKey, preview.TemplateVersionId, "editor");

        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal("page-change", send.RuleKey);
    }

    [Fact]
    public async Task PublishAndNotify_ADuplicateAddress_DoesNotTripTheDriftCheck()
    {
        // The preview, the approved count and the rows actually queued all read the same
        // deduplicated audience, so a duplicate address never looks like drift between them.
        await AddWatchersAsync(2);
        var sharedEmail = $"{Guid.NewGuid():N}@school.test";
        await AddWatcherAsync(sharedEmail);
        await AddWatcherAsync(sharedEmail);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        Assert.Equal(3, preview!.WatcherCount);
        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approvedCount: preview.WatcherCount, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        var send = await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(3, send.RecipientCount);
        Assert.Equal(3, await ctx.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == send.Id && r.Status == "Pending"));
        Assert.Equal(1, await ctx.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == send.Id && r.SkipReason == "DuplicateAddress"));
    }

    [Fact]
    public async Task TheCountShownToTheEditor_EqualsTheRowsQueued()
    {
        // Every figure the editor can see, and the rows the send actually writes, have to agree —
        // a mix of a duplicate address, a suppressed follower and an unconfirmed one is what would
        // expose any of them counting differently from the others.
        await AddWatchersAsync(2);
        var sharedEmail = $"{Guid.NewGuid():N}@school.test";
        await AddWatcherAsync(sharedEmail);
        await AddWatcherAsync(sharedEmail);
        var suppressedId = await AddWatcherAsync($"{Guid.NewGuid():N}@school.test");
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == suppressedId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }
        var unconfirmedId = Guid.NewGuid();
        _subscriberIds.Add(unconfirmedId);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = unconfirmedId, UserSub = $"dsi-{unconfirmedId:N}",
                EmailNormalised = $"{unconfirmedId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = null, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = unconfirmedId, PageNodeId = _pageId,
                CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }
        await PublishTemplateAsync();
        await using var readCtx = fixture.CreateContext();

        var recipientCount = await Sut(readCtx).CountRecipientsAsync(_pageId);
        var preview = await Sut(readCtx).PreviewAsync(_pageId);

        Assert.Equal(3, recipientCount);
        Assert.Equal(3, preview!.WatcherCount);

        var result = await PublishAtCurrentTargetAsync(Sut(readCtx), _pageId, approvedCount: preview.WatcherCount, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        var send = await readCtx.NotificationSends.SingleAsync(s => s.PageNodeId == _pageId);
        Assert.Equal(3, send.RecipientCount);
        Assert.Equal(3, await readCtx.NotificationSendRecipients.CountAsync(
            r => r.NotificationSendId == send.Id && r.Status == "Pending"));
    }

    [Fact]
    public async Task PublishAndNotify_WhenTheApprovedRuleNoLongerApplies_ReturnsRuleChanged_AndDoesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approvedVersionId = (await Sut(ctx).PreviewAsync(_pageId))!.TemplateVersionId;

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, "something-else", approvedVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WhenTheRulesTemplateChangedAfterApproval_ReturnsRuleChanged_AndQueuesNothing()
    {
        // The editor approved the rule's key on the confirmation screen, but an administrator then
        // re-pointed that same rule at a different template before confirm was pressed. The key
        // alone matching is not enough — the words behind it must match too. A dedicated scoped
        // rule is used (rather than re-pointing the seeded site-wide one) so this test does not
        // leave shared fixture state behind for every other test in the class.
        await AddWatchersAsync(2);
        await AddScopedRuleAsync(PagePath, "First {{PageTitle}}");
        string? approvedRuleKey;
        Guid? approvedVersionId;
        await using (var previewCtx = fixture.CreateContext())
        {
            var preview = await Sut(previewCtx).PreviewAsync(_pageId);
            approvedRuleKey = preview!.RuleKey;
            approvedVersionId = preview.TemplateVersionId;
        }
        Assert.NotEqual("page-change", approvedRuleKey);

        var otherTemplateId = Guid.NewGuid();
        _scopedTemplateIds.Add(otherTemplateId);
        await using (var seed = fixture.CreateContext())
        {
            seed.EmailTemplates.Add(new EmailTemplate
            {
                Id = otherTemplateId, Key = $"rt-{otherTemplateId:N}"[..20], Name = "Re-pointed template",
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            var seedTemplates = new EmailTemplateService(seed);
            await seedTemplates.GetOrCreateDraftAsync(otherTemplateId, "admin");
            await seedTemplates.SaveDraftAsync(
                otherTemplateId, "Re-pointed {{PageTitle}}", "{{PageTitle}} [Unsubscribe]({{UnsubscribeUrl}})", "admin");
            await seedTemplates.PublishDraftAsync(otherTemplateId, "admin");
            var otherKey = (await seedTemplates.GetDetailAsync(otherTemplateId))!.Summary.Key;

            var seedRules = new NotificationRuleService(seed, seedTemplates);
            var ruleRow = await seed.NotificationRules.SingleAsync(r => r.Key == approvedRuleKey);
            var updateResult = await seedRules.UpdateAsync(ruleRow.Id,
                new NotificationRuleInput
                {
                    Name = ruleRow.Name, ScopePathPrefix = ruleRow.ScopePathPrefix,
                    EmailTemplateKey = otherKey, IsEnabled = true
                },
                "admin");
            Assert.True(updateResult.Succeeded,
                updateResult.Errors.Count > 0 ? updateResult.Errors[0].Value : "update failed silently");
        }

        // A fresh context for the decision: PublishAndNotifyAsync must see the row as it now
        // actually is in the database, not whatever PreviewAsync's own earlier read left cached in
        // an identity map.
        await using var ctx = fixture.CreateContext();
        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, approvedRuleKey, approvedVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WhenANewVersionOfTheSameTemplatePublishesAfterApproval_ReturnsRuleChanged()
    {
        // Same rule, same template, but a newer version went out between the confirmation screen
        // loading and the button being pressed. The rule key alone cannot tell the two apart.
        await AddWatchersAsync(2);
        await PublishTemplateAsync(subject: "V1 {{PageTitle}}");
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx).PreviewAsync(_pageId);
        var approvedRuleKey = preview!.RuleKey;
        var approvedVersionId = preview.TemplateVersionId;

        await using (var seed = fixture.CreateContext())
        {
            var seedTemplates = new EmailTemplateService(seed);
            await seedTemplates.GetOrCreateDraftAsync(_templateId, "admin");
            await seedTemplates.SaveDraftAsync(
                _templateId, "V2 {{PageTitle}}", "V2 body [link]({{UnsubscribeUrl}})", "admin");
            await seedTemplates.PublishDraftAsync(_templateId, "admin");
        }

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, approvedRuleKey, approvedVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WithNoApprovedRuleKey_ReturnsRuleChanged_AndDoesNothing()
    {
        // A confirmation page with no approved-rule field at all — a client that dropped it — must
        // not silently fall through to whatever rule now resolves.
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approvedVersionId = (await Sut(ctx).PreviewAsync(_pageId))!.TemplateVersionId;

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, null, approvedVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WithBlankApprovedRuleKey_ReturnsRuleChanged_AndDoesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approvedVersionId = (await Sut(ctx).PreviewAsync(_pageId))!.TemplateVersionId;

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, "  ", approvedVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
    }

    [Fact]
    public async Task PublishAndNotify_WithNoApprovedTemplateVersionId_ReturnsRuleChanged_AndDoesNothing()
    {
        await AddWatchersAsync(2);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approvedRuleKey = (await Sut(ctx).PreviewAsync(_pageId))!.RuleKey;

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, approvedRuleKey, null, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WithNoPublishedTemplate_ReturnsNoRuleAndPublishesNothing()
    {
        // The rule that would otherwise cover this page points at a template with no published
        // version, so it is skipped — this page has no rule covering it at all. An editor who
        // pressed "publish and notify" and got a silent publish would reasonably believe the
        // emails went out.
        await AddWatchersAsync(2);
        await using var ctx = fixture.CreateContext();

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, null, null, "editor");

        Assert.Equal(PublishAndNotifyResult.NoRule, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WhenOnlyTheRulesTemplateIsUnpublished_ReturnsNoRule()
    {
        // A scoped rule covers this exact page, but its template has never been published, and
        // every broader rule (the seeded site-wide one) is disabled. Nothing falls through to cover
        // it, so this is "no rule" rather than "no words" — the distinction the editor sees on the
        // interstitial.
        await AddWatchersAsync(2);
        var brokenTemplateId = Guid.NewGuid();
        _scopedTemplateIds.Add(brokenTemplateId);
        var brokenRuleId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext())
        {
            seed.EmailTemplates.Add(new EmailTemplate
            {
                Id = brokenTemplateId, Key = $"rt-{brokenTemplateId:N}"[..20], Name = "Never published",
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            var seedTemplates = new EmailTemplateService(seed);
            await seedTemplates.GetOrCreateDraftAsync(brokenTemplateId, "admin");
            await seedTemplates.SaveDraftAsync(
                brokenTemplateId, "Draft {{PageTitle}}", "Draft body [link]({{UnsubscribeUrl}})", "admin");
            var brokenKey = (await seedTemplates.GetDetailAsync(brokenTemplateId))!.Summary.Key;

            // Inserted directly rather than through the service: CreateAsync refuses to point a new
            // rule at an unpublished template, which is exactly the state this test needs to set up.
            seed.NotificationRules.Add(new NotificationRule
            {
                Id = brokenRuleId, Key = $"rt-broken-{brokenRuleId:N}"[..20], Name = "Scoped broken rule",
                Trigger = EmailTemplateTriggers.PagePublished, ScopePathPrefix = PagePath,
                EmailTemplateKey = brokenKey, Audience = NotificationRuleAudiences.PageWatchers,
                IsEnabled = true, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
            _ruleIds.Add(brokenRuleId);
        }
        await DisableAllEnabledRulesAsync();
        // DisableAllEnabledRulesAsync disabled both the seeded site-wide rule and the scoped broken
        // rule created above (both were enabled at that point) — restore only the scoped one, so
        // this test ends up with the broken rule covering the page and every broader rule off.
        await using (var restore = fixture.CreateContext())
        {
            await restore.NotificationRules.Where(r => r.Id == brokenRuleId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsEnabled, true));
        }
        await using var ctx = fixture.CreateContext();

        var result2 = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, 2, null, null, "editor");

        Assert.Equal(PublishAndNotifyResult.NoRule, result2);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_ForAnUnknownPage_IsRefused()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Equal(PublishAndNotifyResult.NoSuchPage,
            await PublishAtCurrentTargetAsync(Sut(ctx), Guid.NewGuid(), 0, null, null, "editor"));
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
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approvedCount: 900, preview!.RuleKey, preview.TemplateVersionId, "editor");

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
        var preview = await Sut(ctx).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approvedCount: 3, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
    }

    // ── Volume guard ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ASendAboveTheCeiling_IsRefused_PublishesNothing_AndWarns()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 2);
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);
        Assert.Equal(2, preview!.RecipientCeiling);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings, logger), _pageId, approvedCount: 3, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RecipientCeilingExceeded, result);
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
        Assert.Contains(logger.Warnings, w => w.Contains("Refused a send", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Warnings, w => w.Contains('@'));
    }

    [Fact]
    public async Task ASendAboveTheCeiling_WithTheOverride_GoesAhead_AndWarns()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 2);
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings, logger), _pageId, approvedCount: 3, preview!.RuleKey, preview.TemplateVersionId, "editor", overrideCeiling: true);

        Assert.Equal(PublishAndNotifyResult.Published, result);
        Assert.True(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
        Assert.Contains(logger.Warnings, w => w.Contains("confirmed explicitly", StringComparison.Ordinal));
    }

    // Puts the trailing history the anomaly check reads under the test's control. The newest
    // sends in the table form that history, so these sit in the future and outrank anything an
    // earlier test left behind. They belong to this test's page, so DisposeAsync removes them.
    private async Task AddRecentSendsAsync(
        int count, int recipientCount, string kind = "PageChanged", int startMinute = 0)
    {
        await using var ctx = fixture.CreateContext();
        for (var i = 0; i < count; i++)
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = Guid.NewGuid(), Kind = kind, PageNodeId = _pageId, Subject = "History",
                CreatedAtUtc = DateTime.UtcNow.AddDays(1).AddMinutes(startMinute + i), RecipientCount = recipientCount
            });
        }
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ASendMoreThanTenTimesTheTrailingMedian_GoesAhead_AndWarnsWithoutAnAddress()
    {
        await AddRecentSendsAsync(20, recipientCount: 1);
        await AddWatchersAsync(11);
        await PublishTemplateAsync();
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 1000);
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings, logger), _pageId, approvedCount: 11, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("times the median", warning, StringComparison.Ordinal);
        Assert.DoesNotContain('@', warning);
    }

    [Fact]
    public async Task ASendOfExactlyTenTimesTheTrailingMedian_DoesNotWarn()
    {
        await AddRecentSendsAsync(20, recipientCount: 1);
        await AddWatchersAsync(10);
        await PublishTemplateAsync();
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 1000);
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings, logger), _pageId, approvedCount: 10, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task TheTrailingMedian_CountsPageChangeSendsOnly()
    {
        // Welcomes and summaries go to one person each. Newer ones must not pull the median of
        // page announcements down and make an ordinary announcement look anomalous.
        await AddRecentSendsAsync(20, recipientCount: 10);
        await AddRecentSendsAsync(20, recipientCount: 1, kind: "ListWelcome", startMinute: 100);
        await AddWatchersAsync(11);
        await PublishTemplateAsync();
        var logger = new CapturingLogger();
        await using var ctx = fixture.CreateContext();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 1000);
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings, logger), _pageId, approvedCount: 11, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task ASendAtTheCeiling_NeedsNoOverride()
    {
        await AddWatchersAsync(3);
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 3);
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings), _pageId, approvedCount: 3, preview!.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
    }

    [Fact]
    public async Task TheRecipientCeiling_CountsInboxesNotRows()
    {
        // Two rows on the same address are one inbox — the ceiling has to compare against that,
        // not against the row count, or an ordinary duplicate would refuse a send that was never
        // actually going to reach more people than the ceiling allows.
        var sharedEmail = $"{Guid.NewGuid():N}@school.test";
        await AddWatcherAsync(sharedEmail);
        await AddWatcherAsync(sharedEmail);
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 1);
        await using var ctx = fixture.CreateContext();
        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);
        Assert.Equal(1, preview!.WatcherCount);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx, settings), _pageId, approvedCount: preview.WatcherCount, preview.RuleKey, preview.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.Published, result);
    }

    [Fact]
    public async Task PreviewCarriesTheCeiling()
    {
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 250);
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        Assert.Equal(250, preview!.RecipientCeiling);
    }

    [Fact]
    public async Task ANonPositiveCeilingSetting_IsTreatedAsOne()
    {
        await PublishTemplateAsync();
        var settings = new StubSettingService(SettingKeys.NotificationsMaxRecipientsPerSend, 0);
        await using var ctx = fixture.CreateContext();

        var preview = await Sut(ctx, settings).PreviewAsync(_pageId);

        Assert.Equal(1, preview!.RecipientCeiling);
    }

    // ── Send me a copy ──────────────────────────────────────────────────────

    // A page's "send me a copy" mails an address on demand, so it shares the allowance of the other
    // test sends instead of having none: one user cannot get past the hourly limit by using it.
    [Fact]
    public async Task SendMeACopy_EnforcesTheTestSendRateLimits()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        _rateLimiter.AcquireAsync(
                Arg.Is<string>(k => k.StartsWith("test-send:user-hour:")), Arg.Any<int>(),
                Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(false, 21, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(30)));
        await using var ctx = fixture.CreateContext();

        var sent = await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test", "editor", "editor-user-id");

        Assert.Equal(PreviewCopyResult.RateLimited, sent);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
        await _rateLimiter.Received().AcquireAsync(
            "test-send:user-hour:editor-user-id", Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendMeACopy_SendsExactlyOneEmail_AndPublishesNothing()
    {
        await AddWatchersAsync(5);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        Assert.Equal(PreviewCopyResult.Sent, await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test"));

        await _mailer.Received(1).SendRenderedAsync(
            "editor@school.test", Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _pageNodes.DidNotReceiveWithAnyArgs().PublishDraftAsync(default, default);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task SendMeACopy_WhenTheEditorsAddressIsSuppressed_ReturnsSuppressed_AndSendsNothing()
    {
        await PublishTemplateAsync();
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using (var seed = fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = null, EmailNormalised = "blocked.editor@school.test", Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).SendMeACopyAsync(_pageId, "Blocked.Editor@school.test");

        Assert.Equal(PreviewCopyResult.Suppressed, result);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
    }

    // A blocked address is refused before the test-send limits are counted, so the editor's
    // hourly and daily allowance is not spent on a copy that was never going to be sent.
    [Fact]
    public async Task SendMeACopy_ToASuppressedAddress_SpendsNoTestSendAllowance()
    {
        await PublishTemplateAsync();
        var email = await SeedSuppressedAddressAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).SendMeACopyAsync(_pageId, email, userId: "editor-1");

        Assert.Equal(PreviewCopyResult.Suppressed, result);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    // A blocked address is refused before the preview is built. With nothing to preview the
    // editor still learns that the address is blocked, not only that the copy was not sent.
    [Fact]
    public async Task SendMeACopy_ToASuppressedAddress_SaysSuppressed_EvenWhenThereIsNothingToPreview()
    {
        var email = await SeedSuppressedAddressAsync();
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).SendMeACopyAsync(_pageId, email, userId: "editor-1");

        Assert.Equal(PreviewCopyResult.Suppressed, result);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    private async Task<string> SeedSuppressedAddressAsync()
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        var email = $"blocked-{id:N}@school.test";
        await using var seed = fixture.CreateContext();
        seed.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await seed.SaveChangesAsync();
        return email;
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

    // ── CanNotifyAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task CanNotify_TrueWhenARuleCovers()
    {
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();

        Assert.True(await Sut(ctx).CanNotifyAsync(_pageId));
    }

    [Fact]
    public async Task CanNotify_FalseWhenEveryPagePublishedRuleIsDisabled()
    {
        await DisableAllEnabledRulesAsync();
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).CanNotifyAsync(_pageId));
    }

    [Fact]
    public async Task CanNotify_FalseWhenTheOnlyCoveringRulesTemplateIsUnpublished()
    {
        // The template has no published version, so the site-wide rule pointing at it is skipped.
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).CanNotifyAsync(_pageId));
    }

    [Fact]
    public async Task CanNotify_FalseForAMissingPage()
    {
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).CanNotifyAsync(Guid.NewGuid()));
    }

    // ── Publish windows ──────────────────────────────────────────────────────

    [Fact]
    public async Task PublishAndNotify_WhenAScheduledVersionStartsBetweenConfirmAndSend_IsRefusedAsRuleChanged()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approved = await Sut(ctx).PreviewAsync(_pageId);

        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(
            _templateId, "Newer subject {{PageTitle}}", "Newer body [link]({{UnsubscribeUrl}})", "admin");
        await templates.ScheduleVersionAsync(_templateId, 2, DateTime.UtcNow.AddMinutes(5), null, "admin");

        // The moment between the confirm page loading and the button being pressed, simulated
        // directly: the version's own schedule cannot be back-dated through the service (only "now"
        // or a future date is ever accepted), but the clock passing it is exactly this.
        await using (var raw = fixture.CreateContext())
        {
            var v2 = await raw.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId && v.VersionId == 2);
            // Simply "now": real wall-clock time has already moved on from v1's own publish moment
            // earlier in this test, so this is later than v1's window without needing an offset.
            v2.PublishFromUtc = DateTime.UtcNow;
            await raw.SaveChangesAsync();
        }

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approved!.WatcherCount, approved.RuleKey, approved.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.RuleChanged, result);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public Task PublishAndNotify_WhenTheVersionWasDeletedAfterTheConfirmPage_ReturnsNoTemplate_AndPublishesNothing() =>
        AssertNoTemplateWhenChangedInsideTheLockWindowAsync(
            "UPDATE email_template_versions SET deleted_at_utc = now() WHERE id = @id");

    [Fact]
    public Task PublishAndNotify_WhenTheTemplateWasArchivedAfterTheConfirmPage_ReturnsNoTemplate_AndPublishesNothing() =>
        AssertNoTemplateWhenChangedInsideTheLockWindowAsync(
            "UPDATE email_templates SET archived_at_utc = now() " +
            "WHERE id = (SELECT email_template_id FROM email_template_versions WHERE id = @id)");

    [Fact]
    public Task PublishAndNotify_WhenTheVersionExpiredAfterTheConfirmPage_ReturnsNoTemplate_AndPublishesNothing() =>
        AssertNoTemplateWhenChangedInsideTheLockWindowAsync(
            "UPDATE email_template_versions SET publish_from_utc = now() - interval '1 hour', " +
            "publish_to_utc = now() - interval '1 second' WHERE id = @id");

    // Forces the exact race the FOR SHARE check exists for: the version changes (bypassing the
    // service's own "not while live" guard the same way a genuine concurrent transaction would have
    // to) in the narrow window inside PublishAndNotifyAsync itself, between it resolving the rule
    // and it taking the lock. A plain "change it first, then call the notifier" cannot reach this
    // branch: the rule resolution the notifier redoes from scratch would simply stop seeing the
    // version at all and refuse earlier, as RuleChanged.
    private async Task AssertNoTemplateWhenChangedInsideTheLockWindowAsync(string changeSql)
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approved = await Sut(ctx).PreviewAsync(_pageId);
        var versionId = approved!.TemplateVersionId!.Value;

        await using var holder = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await holder.OpenAsync();
        await using var holderTx = await holder.BeginTransactionAsync();
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "LOCK TABLE notification_sends IN ACCESS EXCLUSIVE MODE", holder, holderTx))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        var notifyTask = Task.Run(async () =>
        {
            await using var ctxB = fixture.CreateContext();
            return await PublishAtCurrentTargetAsync(Sut(ctxB), _pageId, approved.WatcherCount, approved.RuleKey, approved.TemplateVersionId, "editor");
        });

        // The notifier's own trailing-sends read for the volume guard is the only query it issues
        // against this table before the transaction that takes the version lock, so it is what
        // blocks behind the held lock above.
        await WaitUntilBlockedOnSendsTableAsync(notifyTask);
        Assert.False(notifyTask.IsCompleted);

        await using (var changeConn = new Npgsql.NpgsqlConnection(fixture.ConnectionString))
        {
            await changeConn.OpenAsync();
            await using var changeCommand = new Npgsql.NpgsqlCommand(changeSql, changeConn);
            changeCommand.Parameters.AddWithValue("id", versionId);
            await changeCommand.ExecuteNonQueryAsync();
        }

        await holderTx.CommitAsync();
        var result = await notifyTask;

        Assert.Equal(PublishAndNotifyResult.NoTemplate, result);
        await _pageNodes.DidNotReceive().PublishDraftAsync(Arg.Any<Guid>(), Arg.Any<string?>());
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task PublishAndNotify_WhenTheTemplatesWindowHasEnded_ReturnsNoRule()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        await using var ctx = fixture.CreateContext();
        var approved = await Sut(ctx).PreviewAsync(_pageId);

        var templates = new EmailTemplateService(ctx);
        var version = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        await TemplateWindowTestHelper.EndWindowAsync(templates, _templateId, version.VersionId, version.PublishFromUtc);

        var result = await PublishAtCurrentTargetAsync(Sut(ctx), _pageId, approved!.WatcherCount, approved.RuleKey, approved.TemplateVersionId, "editor");

        Assert.Equal(PublishAndNotifyResult.NoRule, result);
        Assert.False(await ctx.NotificationSends.AnyAsync(s => s.PageNodeId == _pageId));
    }

    [Fact]
    public async Task SendMeACopy_StampsTheEmailAsSentByTheEditor()
    {
        await AddWatchersAsync(1);
        await PublishTemplateAsync();
        string? seen = null;
        _mailer.SendRenderedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen = EmailLogSentByScope.Current;
                return new NotifySendOutcome { Succeeded = true, MessageId = "n-1" };
            });
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SendMeACopyAsync(_pageId, "editor@school.test", "editor-subject-1");

        Assert.Equal("editor-subject-1", seen);
        Assert.Null(EmailLogSentByScope.Current);
    }
}
