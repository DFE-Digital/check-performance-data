using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A page change from the editor's publish to the summary email in an inbox, with the real pieces
/// in sequence: the publish-and-notify path holds the change for summary followers, the gather
/// queues the summary, and the outbox drain renders and sends it. Only the email sender and the
/// clock are fake. Every test uses its own dates in 2032 so runs never collide.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class DigestEndToEndTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string BaseUrl = "https://cpd.test";

    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _createdTemplateIds = [];
    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly INotifyAcceptedLookup _lookup = Substitute.For<INotifyAcceptedLookup>();
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // 08:05 UTC is after the 08:00 due time in London (winter time in March until the 28th).
    private static DateTimeOffset At(int month, int day, int hour = 8, int minute = 5) =>
        new(2032, month, day, hour, minute, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "notify-1" });

        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
        var seed = new EmailTemplateService(ctx, null, new FakeClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var before = await ctx.EmailTemplates.Select(t => t.Id).ToListAsync();
        await seed.EnsureSystemTemplatesAsync();
        _createdTemplateIds.AddRange(
            (await ctx.EmailTemplates.Select(t => t.Id).ToListAsync()).Except(before));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var runs = await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2032).ToListAsync();
        var digestSendIds = runs.Where(r => r.NotificationSendId != null).Select(r => r.NotificationSendId!.Value).ToList();
        var pageSendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        var sendIds = digestSendIds.Concat(pageSendIds).ToList();
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2032).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodeVersions.Where(v => _pageIds.Contains(v.PageNodeId)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateEvents.Where(e => _createdTemplateIds.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _createdTemplateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _createdTemplateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    // ── Setup ───────────────────────────────────────────────────────────────

    private async Task<Guid> LivePageAsync(string title)
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        _pageIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"digest-e2e-{slug}", Title = title,
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        // The summary lists only pages that are live now. The page service is a fake, so the
        // live version is written here.
        ctx.PageNodeVersions.Add(new PageNodeVersion
        {
            Id = Guid.NewGuid(), PageNodeId = id, VersionId = 1, IsCurrent = true,
            PublishFrom = DateTime.UtcNow.AddDays(-30), CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        _pageNodes.GetNodeByIdAsync(id).Returns(new PageNodeDto
        {
            Id = id, Segment = slug, Path = $"digest-e2e-{slug}", Title = title, PageType = "content"
        });
        _pageNodes.IsPublishedAsync(id).Returns(true);
        return id;
    }

    private async Task<(Guid Id, string Email)> FollowerAsync(string cadence, params Guid[] pageIds)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        var email = $"{id:N}@school.test";
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow, DigestCadence = cadence
        });
        foreach (var pageId in pageIds)
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
        return (id, email);
    }

    private async Task JoinListAsync(Guid subscriberId)
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"de-{listId:N}"[..16], Name = "KS4 updates", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    // ── The real pieces ─────────────────────────────────────────────────────

    private async Task PublishAsync(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        var limits = new TestSendRateLimits(
            _rateLimiter, new NotificationAbuseSettings(), new NotificationHostEnvironment("test-env", false));
        var notifier = new PagePublishNotifier(
            ctx, _pageNodes, templates, new NotificationOutbox(ctx), _mailer,
            Options.Create(new NotifySettings { ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString() }),
            new NotificationRuleService(ctx, templates), limits, new Fixtures.StubSettingService());
        var preview = await notifier.PreviewAsync(pageId);
        var result = await notifier.PublishAndNotifyAsync(pageId,
            new PublishAndNotifyApproval(
                preview!.WatcherCount, preview.RuleKey, preview.TemplateVersionId, preview.TargetVersion,
                TargetMinorVersion: preview.TargetMinorVersion),
            "editor");
        Assert.Equal(PublishAndNotifyResult.Published, result.Result);
    }

    private static ISettingService Settings()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(8);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(1);
        return settings;
    }

    private async Task<DigestGatherResult> GatherAsync(string cadence, DateTimeOffset now)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now)).RunCadenceAsync(cadence);
    }

    private Task DrainAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped<PortalDbContext>(_ => fixture.CreateContext());
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        services.AddScoped<INotificationOutbox, NotificationOutbox>();
        services.AddScoped<IEmailTemplateService, EmailTemplateService>();
        services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
        services.AddScoped<INotificationEmailComposer, PageChangedEmailComposer>();
        services.AddScoped<IDigestItemReader, DigestItemReader>();
        services.AddScoped<INotificationEmailComposer, DailyDigestEmailComposer>();
        services.AddScoped<INotificationEmailComposer, WeeklyDigestEmailComposer>();
        services.AddSingleton(_pageNodes);
        services.AddSingleton(Options.Create(new NotifySettings
        {
            ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString(), LinkBaseUrl = BaseUrl + "/"
        }));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<EmailLog>>(NullLogger<EmailLog>.Instance);
        services.AddSingleton<IEmailLog, EmailLog>();
        services.AddSingleton(_mailer);
        services.AddSingleton(_lookup);
        services.AddSingleton<ISettingService>(new StubSettingService(SettingKeys.NotificationsSendsPerMinute, 600));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<NotificationOutboxJob>>(NullLogger<NotificationOutboxJob>.Instance);
        var runtime = Substitute.For<INotifyRuntime>();
        var liveState = new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Test service", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send);
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(liveState);
        runtime.RefreshAsync(Arg.Any<CancellationToken>()).Returns(liveState);
        runtime.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        runtime.GetChannelAsync(Arg.Any<NotifyChannelPurpose>(), Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(Substitute.For<INotifyEmailClient>(), null, false, null, null, null));
        services.AddSingleton(runtime);

        var provider = services.BuildServiceProvider();
        return Run(provider);

        static async Task Run(ServiceProvider provider)
        {
            await using (provider) await NotificationOutboxJob.RunOnceAsync(provider, CancellationToken.None);
        }
    }

    private sealed record Sent(string Subject, string Body, string? OneClick);

    private List<Sent> SentTo(string email) => _mailer.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync)
            && (string)c.GetArguments()[0]! == email)
        .Select(c => c.GetArguments())
        .Select(a => new Sent((string)a[1]!, (string)a[2]!, (string?)a[3]))
        .ToList();

    private async Task<NotificationSend> PageSendAsync(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSends.SingleAsync(s => s.PageNodeId == pageId);
    }

    // ── Journeys ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Daily_ImmediateFollowerIsSentAtOnce_DailyFollowerGetsOneSummary_AndUnsubscribeKeepsLists()
    {
        var page = await LivePageAsync("Exclusions guidance for the digest");
        var immediate = await FollowerAsync(DigestCadence.Immediate, page);
        var daily = await FollowerAsync(DigestCadence.Daily, page);
        await JoinListAsync(daily.Id);

        await PublishAsync(page);
        await DrainAsync();

        // The immediate follower has the page-change email; the daily follower has nothing yet.
        Assert.Single(SentTo(immediate.Email));
        Assert.Empty(SentTo(daily.Email));
        Assert.Null((await PageSendAsync(page)).CompletedAtUtc);

        var gathered = await GatherAsync(DigestCadence.Daily, At(3, 10));
        Assert.Equal(DigestGatherStatus.Queued, gathered.Status);
        Assert.Equal(1, gathered.Recipients);
        await DrainAsync();

        var mail = Assert.Single(SentTo(daily.Email));
        Assert.Contains("Exclusions guidance for the digest", mail.Body, StringComparison.Ordinal);
        Assert.Matches(@"\]\(https://cpd\.test/digest-e2e-[0-9a-f]{12}\)", mail.Body);
        Assert.NotNull(mail.OneClick);
        Assert.Contains($"{BaseUrl}{mail.OneClick}", mail.Body, StringComparison.Ordinal);
        Assert.Single(SentTo(immediate.Email));
        Assert.NotNull((await PageSendAsync(page)).CompletedAtUtc);

        await using (var verify = fixture.CreateContext())
        {
            var scopes = await verify.SubscriberTokens.Where(t => t.SubscriberId == daily.Id).Select(t => t.Scope).ToListAsync();
            Assert.Contains(nameof(SubscriberTokenScope.UnsubscribeAllPages), scopes);
            Assert.DoesNotContain(nameof(SubscriberTokenScope.UnsubscribeAll), scopes);
        }

        // The link in the email stops the page follows and leaves the mailing list alone.
        var token = mail.OneClick![EmailLinkRedaction.UnsubscribePrefix.Length..];
        await using (var redeem = fixture.CreateContext())
        {
            Assert.True(await new SubscriberTokenService(redeem, new Fixtures.StubSettingService()).RedeemAsync(token));
        }
        await using (var after = fixture.CreateContext())
        {
            Assert.Equal(0, await after.PageSubscriptions.CountAsync(s => s.SubscriberId == daily.Id));
            Assert.Equal(1, await after.ListSubscriptions.CountAsync(s => s.SubscriberId == daily.Id));
        }

        // A second pass finds the period done and sends nothing more to anybody.
        Assert.Equal(DigestGatherStatus.AlreadyDone, (await GatherAsync(DigestCadence.Daily, At(3, 10))).Status);
        await DrainAsync();
        Assert.Single(SentTo(daily.Email));
        Assert.Single(SentTo(immediate.Email));
    }

    [Fact]
    public async Task Weekly_TwoChangedPages_AreOneEmailListingBoth()
    {
        var first = await LivePageAsync("Weekly page alpha");
        var second = await LivePageAsync("Weekly page beta");
        var weekly = await FollowerAsync(DigestCadence.Weekly, first, second);

        await PublishAsync(first);
        await PublishAsync(second);
        await DrainAsync();
        Assert.Empty(SentTo(weekly.Email));

        // 2032-03-15 is a Monday, the weekly due day. The daily gather has nothing for this person.
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, At(3, 15))).Status);
        var gathered = await GatherAsync(DigestCadence.Weekly, At(3, 15));
        Assert.Equal(DigestGatherStatus.Queued, gathered.Status);
        Assert.Equal(2, gathered.Items);
        await DrainAsync();

        var mail = Assert.Single(SentTo(weekly.Email));
        Assert.Contains("Weekly page alpha", mail.Body, StringComparison.Ordinal);
        Assert.Contains("Weekly page beta", mail.Body, StringComparison.Ordinal);

        Assert.Equal(DigestGatherStatus.AlreadyDone, (await GatherAsync(DigestCadence.Weekly, At(3, 15))).Status);
        await DrainAsync();
        Assert.Single(SentTo(weekly.Email));
    }

    [Fact]
    public async Task Daily_AddressChangedAfterGather_SkipsTheSummary_AndTheNextSummaryGoesToTheNewAddress()
    {
        var first = await LivePageAsync("Gathered for the old address");
        var second = await LivePageAsync("Changed after the move");
        var daily = await FollowerAsync(DigestCadence.Daily, first, second);

        await PublishAsync(first);
        var gathered = await GatherAsync(DigestCadence.Daily, At(3, 16));
        Assert.Equal(DigestGatherStatus.Queued, gathered.Status);

        // A sign-in moves the subscriber to a new address before the summary is sent.
        var newEmail = $"moved-{daily.Id:N}@school.test";
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == daily.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, newEmail));
        }

        await DrainAsync();

        // The summary was gathered for the old mailbox. It goes to neither address.
        Assert.Empty(SentTo(daily.Email));
        Assert.Empty(SentTo(newEmail));
        await using (var verify = fixture.CreateContext())
        {
            var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == gathered.SendId);
            Assert.Equal("Skipped", row.Status);
            Assert.Equal(NotificationRecipientStates.AddressChanged, row.SkipReason);
            Assert.Null(row.SentToEmail);
            Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == gathered.SendId)).CompletedAtUtc);
        }
        Assert.NotNull((await PageSendAsync(first)).CompletedAtUtc);

        // The next summary goes to the new address. It holds the new change only: the skipped
        // row keeps its own items, so nothing is gathered twice and nothing is left waiting.
        await PublishAsync(second);
        var next = await GatherAsync(DigestCadence.Daily, At(3, 17));
        Assert.Equal(DigestGatherStatus.Queued, next.Status);
        Assert.Equal(1, next.Recipients);
        Assert.Equal(1, next.Items);
        await DrainAsync();

        var mail = Assert.Single(SentTo(newEmail));
        Assert.Contains("Changed after the move", mail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Gathered for the old address", mail.Body, StringComparison.Ordinal);
        Assert.Empty(SentTo(daily.Email));
    }

    // A worker may have sent the summary to the old address before it stopped. The drain asks
    // Notify about that address first, so a summary that went is recorded as Sent, not skipped.
    [Fact]
    public async Task Daily_ReclaimedSummaryNotifyHas_IsSentEvenAfterTheAddressChanged()
    {
        var page = await LivePageAsync("Sent before the worker stopped");
        var daily = await FollowerAsync(DigestCadence.Daily, page);
        await PublishAsync(page);
        var gathered = await GatherAsync(DigestCadence.Daily, At(3, 18));
        Assert.Equal(DigestGatherStatus.Queued, gathered.Status);

        // A worker claimed the row and stopped. Then a sign-in moved the subscriber.
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == gathered.SendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.Status, "Sending")
                    .SetProperty(r => r.Attempts, 1)
                    .SetProperty(r => r.ClaimToken, Guid.NewGuid())
                    .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddHours(-1)));
            await ctx.Subscribers.Where(s => s.Id == daily.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, $"moved-{daily.Id:N}@school.test"));
        }
        _lookup.FindAcceptedAsync(gathered.SendId!.Value.ToString(), daily.Email, Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));

        await DrainAsync();

        Assert.Empty(_mailer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync)));
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == gathered.SendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
    }

    [Fact]
    public async Task Daily_UnfollowBetweenPublishAndGather_SendsNothingAndCompletesThePageSend()
    {
        var page = await LivePageAsync("Unfollowed before the summary");
        var daily = await FollowerAsync(DigestCadence.Daily, page);

        await PublishAsync(page);
        Assert.Null((await PageSendAsync(page)).CompletedAtUtc);

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageSubscriptions.Where(s => s.SubscriberId == daily.Id).ExecuteDeleteAsync();
        }

        var gathered = await GatherAsync(DigestCadence.Daily, At(3, 11));
        Assert.Equal(DigestGatherStatus.NoItems, gathered.Status);
        await DrainAsync();

        Assert.Empty(SentTo(daily.Email));
        Assert.NotNull((await PageSendAsync(page)).CompletedAtUtc);
    }
}
