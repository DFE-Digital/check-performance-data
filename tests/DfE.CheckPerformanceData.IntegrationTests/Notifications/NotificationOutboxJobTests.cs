using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The drain, end to end: a queued send becomes real emails with working unsubscribe links, and
/// the rows record what happened. This is the only test that exercises the whole module in one
/// pass, so it is also where the properties that only emerge in combination are pinned.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class NotificationOutboxJobTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly Guid _templateId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly Guid _listId = Guid.NewGuid();
    private readonly Guid _listTemplateId = Guid.NewGuid();
    private readonly List<Guid> _digestTemplateIds = [];
    private readonly List<Guid> _digestPageIds = [];
    private readonly List<Guid> _digestSendIds = [];
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly IPageNodeService _pageNodes = Substitute.For<IPageNodeService>();
    private readonly INotifyAcceptedLookup _lookup = Substitute.For<INotifyAcceptedLookup>();

    public async Task InitializeAsync()
    {
        var slug = _pageId.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"job-{slug}", Title = "Exclusions guidance",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = IPagePublishNotifier.PageChangedTemplateKey, Name = "Page changed",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        await ClearOutboxPauseAsync();

        _pageNodes.GetNodeByIdAsync(_pageId).Returns(new PageNodeDto
        {
            Id = _pageId, Segment = slug, Path = $"job-{slug}",
            Title = "Exclusions guidance", PageType = "content"
        });
        _pageNodes.IsPublishedAsync(_pageId).Returns(true);
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "notify-abc" });
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        var references = sendIds.Select(id => id.ToString()).ToList();
        await ctx.EmailLogEntries.Where(e => references.Contains(e.ClientReference!)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        var listSendIds = await ctx.NotificationSends
            .Where(s => s.MailingListId == _listId).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients
            .Where(r => listSendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        var listReferences = listSendIds.Select(id => id.ToString()).ToList();
        await ctx.EmailLogEntries.Where(e => listReferences.Contains(e.ClientReference!)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => listSendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients
            .Where(r => _digestSendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        var digestReferences = _digestSendIds.Select(id => id.ToString()).ToList();
        await ctx.EmailLogEntries.Where(e => digestReferences.Contains(e.ClientReference!)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _digestSendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => s.PageNodeId != null && _digestPageIds.Contains(s.PageNodeId.Value)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _digestPageIds.Contains(s.PageNodeId)).ExecuteDeleteAsync();
        await ctx.PageNodeVersions.Where(v => _digestPageIds.Contains(v.PageNodeId)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _digestPageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _digestTemplateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _digestTemplateIds.Contains(t.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => s.MailingListId == _listId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _listTemplateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _listTemplateId).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
        await ClearOutboxPauseAsync();
    }

    // The pause is one row that every drain reads, and the integration database is shared, so a
    // pause one test sets must not hold the outbox for the next.
    private async Task ClearOutboxPauseAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
    }

    // A minimal container holding exactly what the job resolves, so the drain is exercised through
    // its real entry point rather than by calling its internals. The migration seeds sending off
    // and the integration database is shared, so INotifyRuntime is substituted defaulting to Live
    // — every existing drain test keeps draining without touching the shared settings row; only
    // the sending-off tests below override it.
    private ServiceProvider BuildServices(
        string? linkBaseUrl = null, int? sendsPerMinute = null, NotifyMode mode = NotifyMode.Live,
        IEmailTemplateService? templates = null, ILogger<NotificationOutboxJob>? logger = null,
        int markSentFailures = 0, NotifyChannel? notifyChannel = null, IEmailLog? emailLog = null,
        TimeProvider? clock = null, bool releaseFails = false, Func<bool>? sendingOn = null, Func<bool>? keyPresent = null,
        INotificationMailer? mailer = null, bool markSentLost = false, bool revokeFails = false, int markUnavailableFailures = 0)
    {
        var services = new ServiceCollection();
        if (clock is not null) services.AddSingleton(clock);
        services.AddScoped<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>(
            _ => fixture.CreateContext());
        services.AddScoped<DfE.CheckPerformanceData.Persistence.Contexts.IPortalDbContext>(
            sp => sp.GetRequiredService<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>());
        services.AddScoped<NotificationOutbox>();
        var failuresLeft = new[] { markSentFailures };
        var unavailableFailuresLeft = new[] { markUnavailableFailures };
        services.AddScoped<INotificationOutbox>(sp =>
            new MarkSentFailsOutbox(sp.GetRequiredService<NotificationOutbox>(), failuresLeft, releaseFails, markSentLost, unavailableFailuresLeft));
        if (templates is null) services.AddScoped<IEmailTemplateService, EmailTemplateService>();
        else services.AddSingleton(templates);
        if (revokeFails)
        {
            services.AddScoped<ISubscriberTokenService>(sp =>
                new RevokeFailsTokens(new SubscriberTokenService(sp.GetRequiredService<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>(), new Fixtures.StubSettingService())));
        }
        else
        {
            services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
        }
        services.AddScoped<INotificationEmailComposer, PageChangedEmailComposer>();
        services.AddScoped<IListWelcomeDetailsReader, ListWelcomeDetailsReader>();
        services.AddScoped<INotificationEmailComposer, ListWelcomeEmailComposer>();
        services.AddScoped<IDigestItemReader, DigestItemReader>();
        services.AddScoped<INotificationEmailComposer, DailyDigestEmailComposer>();
        services.AddScoped<INotificationEmailComposer, WeeklyDigestEmailComposer>();
        services.AddSingleton(_pageNodes);
        services.AddSingleton(Options.Create(new NotifySettings
        {
            ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString(), LinkBaseUrl = linkBaseUrl
        }));
        services.AddSingleton<ILogger<EmailLog>>(NullLogger<EmailLog>.Instance);
        if (emailLog is null) services.AddSingleton<IEmailLog, EmailLog>();
        else services.AddSingleton(emailLog);
        if (notifyChannel is null)
        {
            services.AddSingleton(mailer ?? _mailer);
            services.AddSingleton(_lookup);
        }
        else
        {
            // The real mailer and the real lookup, over a fake GOV.UK Notify client.
            services.AddSingleton<ILogger<NotificationMailer>>(NullLogger<NotificationMailer>.Instance);
            services.AddScoped<INotificationMailer, NotificationMailer>();
            services.AddScoped<INotifyAcceptedLookup, NotifyAcceptedLookup>();
        }
        // Defaults to the code declared default (600/min), which is far above anything a single
        // test seeds, so existing tests are unaffected unless they explicitly narrow it.
        services.AddSingleton<ISettingService>(
            new StubSettingService(SettingKeys.NotificationsSendsPerMinute, sendsPerMinute ?? 600));
        services.AddSingleton(logger ?? NullLogger<NotificationOutboxJob>.Instance);

        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: mode,
            KeySource: mode == NotifyMode.Live ? ValueSource.Configuration : ValueSource.None,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: mode != NotifyMode.SendingOff,
            ServiceLabel: mode == NotifyMode.Live ? "Test service" : NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [],
            DirectSends: mode == NotifyMode.Live ? DirectSendBehaviour.Send : DirectSendBehaviour.Mock,
            Outbox: mode switch
            {
                NotifyMode.Live => OutboxBehaviour.Send,
                NotifyMode.NoKey => OutboxBehaviour.Simulate,
                _ => OutboxBehaviour.Hold
            }));
        runtime.IsSendingEnabledAsync(Arg.Any<CancellationToken>())
            .Returns(_ => sendingOn?.Invoke() ?? mode != NotifyMode.SendingOff);
        // The state asked for again before each row: held when sending was switched off or the key
        // removed since the pass began, the same answer the batch-start check gives.
        runtime.RefreshAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var held = !(sendingOn?.Invoke() ?? mode != NotifyMode.SendingOff) || keyPresent?.Invoke() == false;
            return Task.FromResult(new NotifyRuntimeState(
                Mode: held ? NotifyMode.SendingOff : mode,
                KeySource: mode == NotifyMode.Live ? ValueSource.Configuration : ValueSource.None,
                KeyName: null, KeyLast4: null,
                TemplateId: null, TemplateIdSource: ValueSource.None,
                ReplyToId: null, ReplyToIdSource: ValueSource.None,
                SendingEnabled: !held,
                ServiceLabel: "Test service",
                ConfiguredValueWarnings: [],
                DirectSends: held || mode != NotifyMode.Live ? DirectSendBehaviour.Mock : DirectSendBehaviour.Send,
                Outbox: held ? OutboxBehaviour.Hold : mode switch
                {
                    NotifyMode.Live => OutboxBehaviour.Send,
                    NotifyMode.NoKey => OutboxBehaviour.Simulate,
                    _ => OutboxBehaviour.Hold
                }));
        });
        runtime.GetChannelAsync(Arg.Any<NotifyChannelPurpose>(), Arg.Any<CancellationToken>())
            .Returns(notifyChannel ?? new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), null, false, null, null, null));
        services.AddSingleton(runtime);

        return services.BuildServiceProvider();
    }

    private async Task<Guid> SeedSendAsync(
        int watchers = 2, bool signedIn = true, string body = "We updated {{PageTitle}}. [link]({{UnsubscribeUrl}})")
    {
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(
            _templateId, "{{PageTitle}} has changed",
            body, "admin");
        await templates.PublishDraftAsync(_templateId, "admin");

        for (var i = 0; i < watchers; i++)
        {
            var id = Guid.NewGuid();
            _subscriberIds.Add(id);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = $"{id:N}@school.test",
                Origin = signedIn ? "SignedIn" : "Anonymous", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();

        // The version this call just published: overlapping windows are allowed, so a second call
        // to this helper leaves an earlier version's window still open too — the highest version
        // number is always the one just given dates above.
        var versionId = await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _templateId && v.PublishFromUtc != null)
            .OrderByDescending(v => v.VersionId)
            .Select(v => v.Id).FirstAsync();

        var sendId = await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Exclusions guidance has changed", versionId, "editor", "page-change");

        return sendId!.Value;
    }

    // A queued list welcome for one person, as the join writes it: the list, a published welcome
    // template, the subscriber, the membership (unless the person already left) and the send.
    private async Task<(Guid SendId, Guid SubscriberId)> SeedListWelcomeAsync(
        bool signedIn = true, bool stillMember = true)
    {
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = $"jw-{_listId:N}"[..16], Name = "KS4 updates", IsActive = true, NameCollection = NameCollection.Optional,
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _listTemplateId, Key = $"jw-tpl-{_listTemplateId:N}"[..20], Name = "Welcome",
            Trigger = EmailTemplateTriggers.ListJoined, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_listTemplateId, "admin");
        await templates.SaveDraftAsync(
            _listTemplateId, "Joined {{ListName}}",
            "Hello {{FirstName|there}}, welcome to {{ListName}}. Manage: {{ManageUrl}} Leave: {{UnsubscribeUrl}}", "admin");
        await templates.PublishDraftAsync(_listTemplateId, "admin");
        var versionId = await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _listTemplateId && v.PublishFromUtc != null)
            .OrderByDescending(v => v.VersionId).Select(v => v.Id).FirstAsync();

        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = signedIn ? $"dsi-{subscriberId:N}" : null,
            EmailNormalised = $"{subscriberId:N}@school.test", Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        if (stillMember)
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = _listId,
                CreatedAtUtc = DateTime.UtcNow, FirstName = "Sam", LastName = "Taylor"
            });
        }
        var sendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "ListWelcome", MailingListId = _listId, EmailTemplateVersionId = versionId,
            Subject = "You have joined KS4 updates", CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = "Pending", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return (sendId, subscriberId);
    }

    [Fact]
    public async Task Drain_ListWelcome_RendersTheListNameAndALeaveLink()
    {
        var (sendId, _) = await SeedListWelcomeAsync();
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            "Joined KS4 updates",
            Arg.Is<string>(b => b.Contains("Hello Sam, welcome to KS4 updates.", StringComparison.Ordinal)
                && b.Contains("Manage: /notifications", StringComparison.Ordinal)
                && b.Contains("/notifications/unsubscribe/", StringComparison.Ordinal)),
            Arg.Is<string?>(u => u != null && u.Contains("/notifications/unsubscribe/", StringComparison.Ordinal)),
            sendId.ToString(), Arg.Any<CancellationToken>());
        await using var verify = fixture.CreateContext();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId)).Status);
    }

    [Fact]
    public async Task Drain_ListWelcome_PersonLeftTheListFirst_IsSkippedUnsubscribed()
    {
        var (sendId, _) = await SeedListWelcomeAsync(stillMember: false);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Unsubscribed", row.SkipReason);
    }

    [Fact]
    public async Task Drain_ListWelcome_SendingOff_LeavesTheRowWaiting()
    {
        var (sendId, _) = await SeedListWelcomeAsync();
        await using var services = BuildServices(mode: NotifyMode.SendingOff);

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(0, processed);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default);
        await using var verify = fixture.CreateContext();
        Assert.Equal("Pending", (await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId)).Status);
    }

    [Fact]
    public async Task Drain_ListWelcome_FakeMode_MarksMocked()
    {
        var (sendId, _) = await SeedListWelcomeAsync();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome
            {
                Succeeded = true, MessageId = "notify-fake-1", Mocked = true, MockReason = NotifyMockReason.NoKey
            });
        await using var services = BuildServices(mode: NotifyMode.NoKey);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Sent", row.Status);
        Assert.True(row.Mocked);
    }

    [Fact]
    public async Task Drain_ListWelcome_AnonymousMember_GetsAPreferencesLink()
    {
        await SeedListWelcomeAsync(signedIn: false);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<string>(b => b.Contains("Manage: /notifications/preferences/", StringComparison.Ordinal)
                && !b.Contains("Manage: /notifications ", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private sealed record SeededDigest(
        Guid SendId, Guid RecipientId, Guid SubscriberId, IReadOnlyList<Guid> PageIds, IReadOnlyList<Guid> SubscriptionIds);

    // A digest as the gather job leaves it: one send, one Pending row for the person, and one item
    // for each page that changed, pointing at the row and at the page-change send of that page.
    private async Task<SeededDigest> SeedDigestAsync(
        string kind = "DailyDigest", bool signedIn = true, int pages = 2, bool livePages = true,
        bool erased = false)
    {
        await using var ctx = fixture.CreateContext();
        var templateId = Guid.NewGuid();
        _digestTemplateIds.Add(templateId);
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = templateId, Key = $"dg-{templateId:N}"[..20], Name = "Digest",
            Trigger = EmailTemplateTriggers.PageDigest, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(templateId, "admin");
        await templates.SaveDraftAsync(
            templateId, "Pages that changed",
            "Changed:\n{{DigestItems}}\nManage: {{ManageUrl}} Stop: {{UnsubscribeUrl}}", "admin");
        await templates.PublishDraftAsync(templateId, "admin");
        var versionId = await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.PublishFromUtc != null)
            .OrderByDescending(v => v.VersionId).Select(v => v.Id).FirstAsync();

        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = signedIn ? $"dsi-{subscriberId:N}" : null,
            EmailNormalised = $"{subscriberId:N}@school.test", Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        var digestSendId = Guid.NewGuid();
        _digestSendIds.Add(digestSendId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = digestSendId, Kind = kind, EmailTemplateVersionId = versionId, Subject = "Pages that changed",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        var recipientId = Guid.NewGuid();
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = recipientId, NotificationSendId = digestSendId, SubscriberId = erased ? null : subscriberId,
            Status = "Pending", CreatedAtUtc = DateTime.UtcNow
        });
        var pageIds = new List<Guid>();
        var subscriptionIds = new List<Guid>();
        for (var i = 1; i <= pages; i++)
        {
            var pageId = Guid.NewGuid();
            _digestPageIds.Add(pageId);
            pageIds.Add(pageId);
            var slug = pageId.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = pageId, Segment = slug, Path = $"dg-{slug}", Title = $"Digest page {i}",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            if (livePages)
            {
                ctx.PageNodeVersions.Add(new PageNodeVersion
                {
                    Id = Guid.NewGuid(), PageNodeId = pageId, VersionId = 1, IsCurrent = true,
                    PublishFrom = DateTime.UtcNow.AddDays(-30), CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
                });
            }
            var subscriptionId = Guid.NewGuid();
            subscriptionIds.Add(subscriptionId);
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = subscriptionId, SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            var changeSendId = Guid.NewGuid();
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = changeSendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "changed",
                CreatedAtUtc = new DateTime(2026, 3, 4, 12, 0, 0, DateTimeKind.Utc), CompletedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationDigestItems.Add(new NotificationDigestItem
            {
                Id = Guid.NewGuid(), NotificationSendId = changeSendId, PageSubscriptionId = subscriptionId,
                DigestRecipientId = recipientId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        // The rows are saved in two steps so the recipient row exists before an item points at it.
        await ctx.SaveChangesAsync();
        return new SeededDigest(digestSendId, recipientId, subscriberId, pageIds, subscriptionIds);
    }

    private (string Subject, string Body, string? OneClick) SentFor(Guid sendId)
    {
        var call = _mailer.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync)
                && (string?)c.GetArguments()[4] == sendId.ToString());
        var args = call.GetArguments();
        return ((string)args[1]!, (string)args[2]!, (string?)args[3]);
    }

    private async Task<NotificationSendRecipient> DigestRowAsync(Guid sendId)
    {
        await using var verify = fixture.CreateContext();
        return await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
    }

    [Fact]
    public async Task Drain_Digest_ListsEveryChangedPage_WithLinks()
    {
        var digest = await SeedDigestAsync(pages: 2);
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, _) = SentFor(digest.SendId);
        Assert.Matches(@"\* \[Digest page 1\]\(https://cpd\.test/dg-[0-9a-f]{12}\) \(changed 4 March 2026\)", body);
        Assert.Matches(@"\* \[Digest page 2\]\(https://cpd\.test/dg-[0-9a-f]{12}\) \(changed 4 March 2026\)", body);
        Assert.Equal("Sent", (await DigestRowAsync(digest.SendId)).Status);
    }

    [Fact]
    public async Task Drain_Digest_PageUnfollowedAfterGather_IsLeftOut()
    {
        var digest = await SeedDigestAsync(pages: 2);
        await using (var ctx = fixture.CreateContext())
        {
            // An unfollow deletes the subscription, and the item goes with it.
            await ctx.PageSubscriptions.Where(s => s.Id == digest.SubscriptionIds[0]).ExecuteDeleteAsync();
        }
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, _) = SentFor(digest.SendId);
        Assert.DoesNotContain("Digest page 1", body, StringComparison.Ordinal);
        Assert.Contains("Digest page 2", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Drain_Digest_EveryItemGone_IsSkippedNothingToSend()
    {
        var digest = await SeedDigestAsync(pages: 2);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageSubscriptions.Where(s => digest.SubscriptionIds.Contains(s.Id)).ExecuteDeleteAsync();
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("NothingToSend", row.SkipReason);
    }

    [Fact]
    public async Task Drain_Digest_PageDeleted_IsLeftOut()
    {
        var digest = await SeedDigestAsync(pages: 2);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageNodes.Where(p => p.Id == digest.PageIds[0])
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedDate, DateTime.UtcNow));
        }
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, _) = SentFor(digest.SendId);
        Assert.DoesNotContain("Digest page 1", body, StringComparison.Ordinal);
        Assert.Contains("Digest page 2", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Drain_Digest_EveryPageDeleted_IsSkippedNothingToSend()
    {
        var digest = await SeedDigestAsync(pages: 2);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.PageNodes.Where(p => digest.PageIds.Contains(p.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedDate, DateTime.UtcNow));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        Assert.Equal("NothingToSend", (await DigestRowAsync(digest.SendId)).SkipReason);
    }

    [Fact]
    public async Task Drain_Digest_EveryPageUnpublished_IsSkippedNothingToSend()
    {
        var digest = await SeedDigestAsync(pages: 2, livePages: false);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        Assert.Equal("NothingToSend", (await DigestRowAsync(digest.SendId)).SkipReason);
    }

    [Fact]
    public async Task Drain_Digest_Suppressed_IsSkipped()
    {
        var digest = await SeedDigestAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == digest.SubscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        Assert.Equal("Suppressed", (await DigestRowAsync(digest.SendId)).SkipReason);
    }

    [Fact]
    public async Task Drain_Digest_SendingOff_RowWaits()
    {
        var digest = await SeedDigestAsync();
        await using var services = BuildServices(mode: NotifyMode.SendingOff);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        Assert.Equal("Pending", (await DigestRowAsync(digest.SendId)).Status);
    }

    [Fact]
    public async Task Drain_Digest_FakeMode_MarksMocked()
    {
        var digest = await SeedDigestAsync();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome
            {
                Succeeded = true, MessageId = "notify-fake-1", Mocked = true, MockReason = NotifyMockReason.NoKey
            });
        await using var services = BuildServices(mode: NotifyMode.NoKey);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Sent", row.Status);
        Assert.True(row.Mocked);
    }

    [Fact]
    public async Task Drain_Digest_UnsubscribeLinkIsPagesOnly()
    {
        var digest = await SeedDigestAsync();
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, oneClick) = SentFor(digest.SendId);
        Assert.NotNull(oneClick);
        Assert.Contains($"https://cpd.test{oneClick}", body, StringComparison.Ordinal);
        await using var verify = fixture.CreateContext();
        var tokens = await verify.SubscriberTokens.Where(t => t.SubscriberId == digest.SubscriberId).ToListAsync();
        var scopes = tokens.Select(t => t.Scope).ToList();
        Assert.Contains(nameof(SubscriberTokenScope.UnsubscribeAllPages), scopes);
        Assert.DoesNotContain(nameof(SubscriberTokenScope.UnsubscribeAll), scopes);
    }

    [Fact]
    public async Task Drain_Digest_AnonymousSubscriber_GetsAPreferencesLink()
    {
        var digest = await SeedDigestAsync(signedIn: false);
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, _) = SentFor(digest.SendId);
        Assert.Matches(@"Manage: https://cpd\.test/notifications/preferences/[A-Za-z0-9_-]{43}", body);
    }

    [Fact]
    public async Task Drain_Digest_SignedIn_ManageLinkIsNotifications()
    {
        var digest = await SeedDigestAsync(signedIn: true);
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var (_, body, _) = SentFor(digest.SendId);
        Assert.Contains("Manage: https://cpd.test/notifications ", body, StringComparison.Ordinal);
        await using var verify = fixture.CreateContext();
        Assert.DoesNotContain(
            nameof(SubscriberTokenScope.ManagePreferences),
            await verify.SubscriberTokens.Where(t => t.SubscriberId == digest.SubscriberId)
                .Select(t => t.Scope).ToListAsync());
    }

    [Fact]
    public async Task Drain_Digest_Erased_IsSkippedErased()
    {
        var digest = await SeedDigestAsync(erased: true);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Erased", row.SkipReason);
    }

    private void NotifyRefusesEveryEmail() =>
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "400 ValidationError", Retryable = false });

    [Fact]
    public async Task Drain_Digest_RefusedWith4xx_IsFailedAndNotRetried()
    {
        NotifyRefusesEveryEmail();
        var digest = await SeedDigestAsync();
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
    }

    [Fact]
    public async Task Drain_Digest_StoppedSend_SendsNothing()
    {
        var digest = await SeedDigestAsync();
        await using (var ctx = fixture.CreateContext())
        {
            Assert.Equal(SendStopResult.Stopped, (await new NotificationOutbox(ctx).CancelAsync(digest.SendId, "admin")).Result);
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
    }

    [Fact]
    public async Task Drain_ListWelcome_Suppressed_IsSkipped()
    {
        var (sendId, subscriberId) = await SeedListWelcomeAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == subscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Suppressed", row.SkipReason);
    }

    [Fact]
    public async Task Drain_ListWelcome_Erased_IsSkippedErased()
    {
        var (sendId, _) = await SeedListWelcomeAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.SubscriberId, (Guid?)null));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Erased", row.SkipReason);
    }

    [Fact]
    public async Task Drain_ListWelcome_RefusedWith4xx_IsFailedAndNotRetried()
    {
        NotifyRefusesEveryEmail();
        var (sendId, _) = await SeedListWelcomeAsync();
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await DigestRowAsync(sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
    }

    [Fact]
    public async Task Drain_ListWelcome_StoppedSend_SendsNothing()
    {
        var (sendId, _) = await SeedListWelcomeAsync();
        await using (var ctx = fixture.CreateContext())
        {
            Assert.Equal(SendStopResult.Stopped, (await new NotificationOutbox(ctx).CancelAsync(sendId, "admin")).Result);
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
    }

    [Fact]
    public async Task Drain_Digest_ALinkThatFailsTheGuard_IsFailedAndNeverSent()
    {
        var digest = await SeedDigestAsync(pages: 1);
        await using (var ctx = fixture.CreateContext())
        {
            // A path with a character that breaks a link must stop the whole digest.
            await ctx.PageNodes.Where(p => p.Id == digest.PageIds[0])
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Path, "bad\"path"));
        }
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
        var row = await DigestRowAsync(digest.SendId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
    }

    [Fact]
    public async Task EveryKind_CarriesAnUnsubscribeHeaderAndBodyLink()
    {
        var change = await SeedSendAsync(watchers: 1);
        var (welcome, _) = await SeedListWelcomeAsync();
        var daily = await SeedDigestAsync("DailyDigest");
        var weekly = await SeedDigestAsync("WeeklyDigest");
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        foreach (var sendId in new[] { change, welcome, daily.SendId, weekly.SendId })
        {
            var (_, body, oneClick) = SentFor(sendId);
            Assert.Matches(@"^/notifications/unsubscribe/[A-Za-z0-9_-]{43}$", oneClick);
            Assert.Contains($"https://cpd.test{oneClick}", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ADrainSendsOneEmailPerRecipient_AndMarksThemSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        await using var services = BuildServices();

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(2, processed);
        await _mailer.Received(2).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        await using var verify = fixture.CreateContext();
        Assert.Equal(2, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Live_MarksRowsNotMocked()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices(mode: NotifyMode.Live);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.False(row.Mocked);
    }

    [Fact]
    public async Task NoKeyOnUseFakeHost_SimulatesAndMarksRowsMocked()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        // The mailer is a substitute standing in for INotificationMailer, not the real one — it
        // has no INotifyRuntime of its own to consult, so the mocked-ness it reports has to be
        // stubbed explicitly here, matching what the real mailer would report on a NoKey channel.
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome
            {
                Succeeded = true, MessageId = "notify-fake-1", Mocked = true, MockReason = NotifyMockReason.NoKey
            });
        await using var services = BuildServices(mode: NotifyMode.NoKey);

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(1, processed);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Sent", row.Status);
        Assert.True(row.Mocked);
    }

    [Fact]
    public async Task NoKeyOnRealHost_Holds()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        // KeyUnreadable is one of the Hold-outbox modes on any host, UseFake or not — same as
        // NoKey on a real (non-UseFake) host, which BuildServices has no separate mode value for
        // since the outbox behaviour is identical: held.
        await using var services = BuildServices(mode: NotifyMode.KeyUnreadable);

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(0, processed);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", row.Status);
    }

    [Fact]
    public async Task SendingOff_ClaimsNothing_RowsStayPending()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        await using var services = BuildServices(mode: NotifyMode.SendingOff);

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(0, processed);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default);
        await using var verify = fixture.CreateContext();
        Assert.Equal(2, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    [Fact]
    public async Task SendingOff_StillSettlesStoppedSends()
    {
        // A row stranded Pending on an already-cancelled send (the race SettleAsync's own comment
        // describes: a re-queue landing just before the stop's lock) must still be caught even
        // while sending is off — otherwise it would say "waiting" forever, since the claim
        // excludes cancelled sends outright and the outbox is held besides.
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var cancelCtx = fixture.CreateContext())
        {
            await new NotificationOutbox(cancelCtx).CancelAsync(sendId, "admin", CancellationToken.None);
        }
        await using (var strandCtx = fixture.CreateContext())
        {
            await strandCtx.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Pending"));
        }

        await using var services = BuildServices(mode: NotifyMode.SendingOff);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
    }

    [Fact]
    public async Task SendingTurnedOn_HeldRowsDrain()
    {
        var sendId = await SeedSendAsync(watchers: 2);

        await using (var held = BuildServices(mode: NotifyMode.SendingOff))
        {
            Assert.Equal(0, await NotificationOutboxJob.RunOnceAsync(held, CancellationToken.None));
        }

        await using var resumed = BuildServices(mode: NotifyMode.Live);
        var processed = await NotificationOutboxJob.RunOnceAsync(resumed, CancellationToken.None);

        Assert.Equal(2, processed);
        await using var verify = fixture.CreateContext();
        Assert.Equal(2, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
    }

    [Fact]
    public async Task SendingTurnedOffBetweenPasses_NextPassClaimsNothing()
    {
        await SeedSendAsync(watchers: 2);

        await using (var live = BuildServices(mode: NotifyMode.Live))
        {
            // Drains fully — nothing left for the next pass to claim regardless of mode, so this
            // proves the held-count assertion below is really about the switch, not leftovers.
            await NotificationOutboxJob.RunOnceAsync(live, CancellationToken.None);
        }

        // watchers: 0 — the page's two watchers from above are still subscribed (PageSubscriptions
        // accumulate; nothing here removes them), so a second page-change re-notifies exactly
        // those two rather than a new, larger audience.
        var secondSendId = await SeedSendAsync(watchers: 0);
        await using var offAfter = BuildServices(mode: NotifyMode.SendingOff);
        var processed = await NotificationOutboxJob.RunOnceAsync(offAfter, CancellationToken.None);

        Assert.Equal(0, processed);
        await using var verify = fixture.CreateContext();
        Assert.Equal(2, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == secondSendId && r.Status == "Pending"));
    }

    [Fact]
    public async Task TheRenderedSubjectAndBodyComeFromTheTemplate()
    {
        await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            "Exclusions guidance has changed",
            Arg.Is<string>(b => b.StartsWith("We updated Exclusions guidance.", StringComparison.Ordinal)
                && b.Contains("/notifications/unsubscribe/", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Drain_PageChangedSend_StillRendersThePageEmail()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            "Exclusions guidance has changed",
            Arg.Is<string>(b => b.StartsWith("We updated Exclusions guidance.", StringComparison.Ordinal)),
            Arg.Is<string?>(u => u != null && u.Contains("/notifications/unsubscribe/", StringComparison.Ordinal)),
            sendId.ToString(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Drain_UnknownKind_ParksTheRowAsFailedAndSendsNothing()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Kind, "NoSuchKind"));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
        Assert.Contains("Unknown send kind", row.LastError);
    }

    [Fact]
    public async Task TheSentBody_LinksToThePageOnTheConfiguredHost()
    {
        await SeedSendAsync(watchers: 1);
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<string>(b => b.Contains("https://cpd.test/notifications/unsubscribe/", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheLinkInTheBodyAndTheOneClickHeaderUseTheSameToken()
    {
        // The email has one unsubscribe link, the service's own. The mail client button (the
        // List-Unsubscribe header) and the footer link must remove the same subscription.
        await SeedSendAsync(watchers: 1);
        await using var services = BuildServices(linkBaseUrl: "https://cpd.test/");

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var call = _mailer.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var body = (string)call.GetArguments()[2]!;
        var oneClickUrl = (string?)call.GetArguments()[3];

        Assert.NotNull(oneClickUrl);
        Assert.Matches(@"^/notifications/unsubscribe/[A-Za-z0-9_-]{43}$", oneClickUrl);
        Assert.Contains($"https://cpd.test{oneClickUrl}", body, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "/notifications/unsubscribe/"));
    }

    [Fact]
    public async Task EveryEmailCarriesAWorkingUnsubscribeLinkScopedToThatPerson()
    {
        // The property GOV.UK Notify's terms actually require: the List-Unsubscribe link has to
        // unsubscribe the person who received the email, from the thing they followed.
        await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var call = _mailer.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var unsubscribeUrl = (string?)call.GetArguments()[3];

        Assert.NotNull(unsubscribeUrl);
        Assert.StartsWith("/notifications/unsubscribe/", unsubscribeUrl);

        // It genuinely works, and it removes the right subscription.
        var token = unsubscribeUrl!.Split('/').Last();
        await using var ctx = fixture.CreateContext();
        Assert.True(await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RedeemAsync(token));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && _subscriberIds.Contains(s.SubscriberId)));
    }

    // A follower who confirmed by email cannot sign in, so "Manage your email updates" opens their
    // preferences by a link of their own instead of the signed-in settings page.
    [Fact]
    public async Task AFollowerWhoIsNotSignedIn_GetsAManageLinkToTheirOwnPreferences_AndAWorkingUnsubscribeLink()
    {
        await SeedSendAsync(watchers: 1, signedIn: false, body: "Manage: {{ManageUrl}} Stop: {{UnsubscribeUrl}}");
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var call = _mailer.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var body = (string)call.GetArguments()[2]!;
        var match = System.Text.RegularExpressions.Regex.Match(body, @"/notifications/preferences/([A-Za-z0-9_-]+)");
        Assert.True(match.Success, body);

        await using var ctx = fixture.CreateContext();
        var prefs = await new TokenPreferencesService(ctx).GetAsync(match.Groups[1].Value);
        Assert.Equal(_pageId, Assert.Single(prefs!.Pages).Id);

        var unsubscribe = ((string)call.GetArguments()[3]!).Split('/').Last();
        Assert.True(await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RedeemAsync(unsubscribe));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && _subscriberIds.Contains(s.SubscriberId)));
    }

    [Fact]
    public async Task ASignedInFollower_GetsTheSignedInSettingsLink_AndNoPreferencesToken()
    {
        await SeedSendAsync(watchers: 1, body: "Manage: {{ManageUrl}} Stop: {{UnsubscribeUrl}}");
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var call = _mailer.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var body = (string)call.GetArguments()[2]!;
        Assert.Contains("Manage: /notifications ", body);
        await using var ctx = fixture.CreateContext();
        Assert.False(await ctx.SubscriberTokens.AnyAsync(
            t => _subscriberIds.Contains(t.SubscriberId) && t.Scope == "ManagePreferences"));
    }

    [Fact]
    public async Task TheSendIdTravelsAsTheClientReference()
    {
        // What makes reconciling delivery statuses cost one Notify call per 250 recipients rather
        // than one per recipient.
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
            sendId.ToString(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ANonRetryableRejectionParksTheRecipient()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome
            {
                Succeeded = false, Error = "400 ValidationError", Retryable = false
            });

        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Failed", row.Status);
        // Not left pending for a retry that would fail identically.
        Assert.Null(row.NextAttemptAtUtc);
    }

    [Fact]
    public async Task ARetryableFailureLeavesTheRecipientForAnotherPass()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "503", Retryable = true });

        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Pending", row.Status);
        Assert.NotNull(row.NextAttemptAtUtc);
    }

    // A token that never reached an inbox stays valid for ever, because tokens do not expire. When
    // Notify answered with a 4xx the email certainly did not go out, so its links are revoked.
    [Fact]
    public async Task OutboxRetryableFailures_DoNotInflateLiveTokenCount()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "Status code 429", Retryable = true, NotSent = true });

        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
            await using var due = fixture.CreateContext();
            await due.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        await using (var afterFailures = fixture.CreateContext())
        {
            Assert.Equal(0, await LiveTokensAsync(afterFailures));
        }

        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "notify-abc" });
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        var live = await verify.SubscriberTokens
            .Where(t => _subscriberIds.Contains(t.SubscriberId) && t.RevokedAtUtc == null)
            .GroupBy(t => t.Scope).Select(g => g.Count()).ToListAsync();
        Assert.NotEmpty(live);
        Assert.All(live, count => Assert.Equal(1, count));
    }

    // A 5xx or a timeout does not say whether Notify sent the email. A dead unsubscribe link in a
    // delivered email is worse than a spare live one, so these attempts keep their tokens.
    [Fact]
    public async Task OutboxAmbiguousFailures_KeepTheirTokensLive()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
.Returns(                _ => Task.FromResult(new NotifySendOutcome { Succeeded = false, Error = "Status code 503", Retryable = true }),                _ => Task.FromException<NotifySendOutcome>(new TimeoutException("timed out")));

        await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await using (var afterFiveHundred = fixture.CreateContext())
        {
            Assert.True(await LiveTokensAsync(afterFiveHundred) > 0);
        }

        await using (var make = fixture.CreateContext())
        {
            await make.NotificationSendRecipients.ExecuteUpdateAsync(
                s => s.SetProperty(r => r.NextAttemptAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var before = await CountLiveAsync();
        var callsBefore = _mailer.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        Assert.True(before > 0);

        // The attempt that timed out minted a new link, and that link is still live.
        Assert.True(await CountLiveAsync() > before);
        var timedOutCall = _mailer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync))
            .Skip(callsBefore).Single();
        var unsubscribeUrl = (string?)timedOutCall.GetArguments()[3];
        Assert.NotNull(unsubscribeUrl);
        var token = unsubscribeUrl!.Split('/').Last();

        // The link that went out in the email that may have been delivered still works.
        await using var ctx = fixture.CreateContext();
        Assert.True(await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).RedeemAsync(token));
        Assert.False(await ctx.PageSubscriptions.AnyAsync(
            s => s.PageNodeId == _pageId && _subscriberIds.Contains(s.SubscriberId)));
    }

    private async Task<int> CountLiveAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await LiveTokensAsync(ctx);
    }

    private Task<int> LiveTokensAsync(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        ctx.SubscriberTokens.CountAsync(t => _subscriberIds.Contains(t.SubscriberId) && t.RevokedAtUtc == null);

    [Fact]
    public async Task ADrainWithAnEmptyOutboxDoesNothing()
    {
        await using var services = BuildServices();

        Assert.Equal(0, await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None));
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task Drain_SubscriberSuppressedAfterEnqueue_IsSkippedAndNeverSent()
    {
        // Enqueue-time filtering cannot see a bounce recorded on an earlier send after the rows for
        // this one were already written — the drain has to check again.
        var sendId = await SeedSendAsync(watchers: 2);
        var suppressedId = _subscriberIds[0];
        var suppressedEmail = $"{suppressedId:N}@school.test";

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == suppressedId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(2, processed);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _mailer.DidNotReceive().SendRenderedAsync(
            suppressedEmail, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        await using var verify = fixture.CreateContext();
        var suppressedRow = await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.SubscriberId == suppressedId);
        Assert.Equal("Skipped", suppressedRow.Status);
        Assert.Equal("Suppressed", suppressedRow.SkipReason);
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => t.SubscriberId == suppressedId));

        var send = await verify.NotificationSends.SingleAsync(s => s.Id == sendId);
        Assert.NotNull(send.CompletedAtUtc);
    }

    // The rows of a send are written when the page changes. A person can stop following the page
    // before the drain reaches their row, so the drain checks the follow again.
    private async Task AssertUnfollowedRecipientIsSkippedAsync(Guid sendId, Guid unfollowedId)
    {
        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(2, processed);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _mailer.DidNotReceive().SendRenderedAsync(
            $"{unfollowedId:N}@school.test", Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        await using var verify = fixture.CreateContext();
        var skipped = await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.SubscriberId == unfollowedId);
        Assert.Equal("Skipped", skipped.Status);
        Assert.Equal("Unsubscribed", skipped.SkipReason);

        var stillFollowing = await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.SubscriberId != unfollowedId);
        Assert.Equal("Sent", stillFollowing.Status);
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    [Fact]
    public async Task Drain_SignedInFollowerUnfollowsAfterEnqueue_IsSkippedAndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        var unfollowedId = _subscriberIds[0];

        await using (var ctx = fixture.CreateContext())
        {
            await new SubscriptionService(ctx, new FakeSourceCheck(), NoRules.Service()).UnfollowPageAsync($"dsi-{unfollowedId:N}", _pageId);
        }

        await AssertUnfollowedRecipientIsSkippedAsync(sendId, unfollowedId);
    }

    [Fact]
    public async Task Drain_FollowerUsesTheUnsubscribeLinkAfterEnqueue_IsSkippedAndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 2, signedIn: false);
        var unfollowedId = _subscriberIds[0];

        await using (var ctx = fixture.CreateContext())
        {
            var tokens = new SubscriberTokenService(ctx, new Fixtures.StubSettingService());
            var token = await tokens.MintAsync(unfollowedId, SubscriberTokenScope.UnsubscribePage, pageNodeId: _pageId);
            Assert.True(await tokens.RedeemAsync(token));
        }

        await AssertUnfollowedRecipientIsSkippedAsync(sendId, unfollowedId);
    }

    [Fact]
    public async Task Drain_FollowerStopsThePageOnTheirPreferencesPageAfterEnqueue_IsSkippedAndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 2, signedIn: false);
        var unfollowedId = _subscriberIds[0];

        await using (var ctx = fixture.CreateContext())
        {
            var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(
                unfollowedId, SubscriberTokenScope.ManagePreferences);
            Assert.True(await new TokenPreferencesService(ctx).StopPageAsync(token, _pageId));
        }

        await AssertUnfollowedRecipientIsSkippedAsync(sendId, unfollowedId);
    }

    [Fact]
    public async Task Drain_RowStoppedButAnotherRowForTheSameAddressStillFollows_IsSent()
    {
        // The audience is built per address, so the check is per address too: one row of a
        // mailbox stopping does not stop the email while another row of that mailbox follows.
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false);
        var stoppedId = _subscriberIds[0];
        var otherRowId = Guid.NewGuid();
        _subscriberIds.Add(otherRowId);

        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = otherRowId, UserSub = $"dsi-{otherRowId:N}", EmailNormalised = $"{stoppedId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = otherRowId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            // One row stops on its own, as a signed-in unfollow does. Preferences and unsubscribe
            // links stop every row on the address, so they cannot leave this state.
            await ctx.PageSubscriptions
                .Where(s => s.SubscriberId == stoppedId && s.PageNodeId == _pageId)
                .ExecuteDeleteAsync();
        }

        await using var services = BuildServices();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _mailer.Received(1).SendRenderedAsync(
            $"{stoppedId:N}@school.test", Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await using var verify = fixture.CreateContext();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId && r.SubscriberId == stoppedId)).Status);
    }

    [Fact]
    public async Task Drain_FollowerOfAnUnconfirmedRowOnlyForTheAddress_IsSkipped()
    {
        // Matches the audience: an unconfirmed row that follows the page does not count as a
        // follow of the address. The database only lets a row without a confirmed address
        // follow a page when it has a DfE Sign-in account, so the unconfirmed row has one.
        var sendId = await SeedSendAsync(watchers: 2);
        var stoppedId = _subscriberIds[0];
        var unconfirmedId = Guid.NewGuid();
        _subscriberIds.Add(unconfirmedId);

        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = unconfirmedId, UserSub = $"dsi-{unconfirmedId:N}", EmailNormalised = $"{stoppedId:N}@school.test",
                Origin = "SignedIn", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = unconfirmedId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            await ctx.PageSubscriptions
                .Where(s => s.SubscriberId == stoppedId && s.PageNodeId == _pageId)
                .ExecuteDeleteAsync();
        }

        await AssertUnfollowedRecipientIsSkippedAsync(sendId, stoppedId);
    }

    [Fact]
    public async Task TwoWorkersDrainingTheSameOutbox_SendExactly200Emails()
    {
        // Both production replicas run this loop against the same table. A thread-safe recording
        // mailer stands in for both, since NSubstitute call recording is not itself thread-safe.
        var addresses = new System.Collections.Concurrent.ConcurrentBag<string>();
        var recordingMailer = Substitute.For<INotificationMailer>();
        recordingMailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                addresses.Add((string)callInfo[0]);
                return Task.FromResult(new NotifySendOutcome { Succeeded = true, MessageId = "notify-x" });
            });

        var sendId = await SeedSendAsync(watchers: 200);

        ServiceProvider BuildWithRecordingMailer()
        {
            var services = new ServiceCollection();
            services.AddScoped<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>(
                _ => fixture.CreateContext());
            services.AddScoped<DfE.CheckPerformanceData.Persistence.Contexts.IPortalDbContext>(
                sp => sp.GetRequiredService<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>());
            services.AddScoped<INotificationOutbox, NotificationOutbox>();
            services.AddScoped<IEmailTemplateService, EmailTemplateService>();
            services.AddScoped<ISubscriberTokenService, SubscriberTokenService>();
            services.AddScoped<INotificationEmailComposer, PageChangedEmailComposer>();
            services.AddSingleton(recordingMailer);
            services.AddSingleton(_lookup);
            services.AddSingleton<ILogger<EmailLog>>(NullLogger<EmailLog>.Instance);
            services.AddSingleton<IEmailLog, EmailLog>();
            services.AddSingleton(_pageNodes);
            services.AddSingleton(Options.Create(new NotifySettings
            {
                ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString()
            }));
            // High enough that 200 recipients across both replicas never trips the throttle —
            // this test is about the claim's own disjointness, not the rate limit.
            services.AddSingleton<ISettingService>(
                new StubSettingService(SettingKeys.NotificationsSendsPerMinute, 100_000));
            services.AddSingleton<ILogger<NotificationOutboxJob>>(_ => NullLogger<NotificationOutboxJob>.Instance);

            var runtime = Substitute.For<INotifyRuntime>();
            var liveState = new NotifyRuntimeState(
                Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
                TemplateId: null, TemplateIdSource: ValueSource.None, ReplyToId: null, ReplyToIdSource: ValueSource.None,
                SendingEnabled: true, ServiceLabel: "Test service", ConfiguredValueWarnings: [],
                DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send);
            runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(liveState);
            runtime.RefreshAsync(Arg.Any<CancellationToken>()).Returns(liveState);
            runtime.IsSendingEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
            services.AddSingleton(runtime);

            return services.BuildServiceProvider();
        }

        int drainedA, drainedB;
        do
        {
            await using var spA = BuildWithRecordingMailer();
            await using var spB = BuildWithRecordingMailer();
            var results = await Task.WhenAll(
                NotificationOutboxJob.RunOnceAsync(spA, CancellationToken.None),
                NotificationOutboxJob.RunOnceAsync(spB, CancellationToken.None));
            drainedA = results[0];
            drainedB = results[1];
        } while (drainedA + drainedB > 0);

        Assert.Equal(200, addresses.Count);
        Assert.Equal(200, addresses.Distinct().Count());
        await using var verify = fixture.CreateContext();
        Assert.Equal(200, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent" && r.Attempts == 1));
    }

    // A batch that takes longer than the lease: the rows this worker has not reached yet look
    // abandoned, and the other worker takes them back and sends them. Each row's claim is renewed
    // just before its send, so this worker then skips them instead of sending them a second time.
    [Fact]
    public async Task ABatchSlowerThanTheLease_SendsEachEmailOnce_WhenAnotherWorkerTakesItsTail()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        var sent = new System.Collections.Concurrent.ConcurrentBag<string>();
        var otherMailer = Substitute.For<INotificationMailer>();
        otherMailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                sent.Add((string)callInfo[0]);
                return Task.FromResult(Sent());
            });
        await using var other = BuildServices(mailer: otherMailer);

        var otherRan = false;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var email = (string)callInfo[0];
                sent.Add(email);
                if (!otherRan)
                {
                    otherRan = true;
                    var inFlight = Guid.ParseExact(email[..32], "N");
                    await using (var ctx = fixture.CreateContext())
                    {
                        await ctx.NotificationSendRecipients
                            .Where(r => r.NotificationSendId == sendId && r.Status == "Sending"
                                        && r.SubscriberId != inFlight)
                            .ExecuteUpdateAsync(set => set.SetProperty(
                                r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
                    }

                    await NotificationOutboxJob.RunOnceAsync(other, CancellationToken.None);
                }

                return Sent();
            });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.True(otherRan);
        Assert.Equal(4, sent.Count);
        Assert.Equal(4, sent.Distinct().Count());
        Assert.All(await RowsAsync(sendId), r => Assert.Equal("Sent", r.Status));
    }

    // The switch is read again before each row, so turning sending off stops a batch in flight.
    [Fact]
    public async Task SwitchingSendingOffMidBatch_StopsTheRestOfTheBatch_WithNoAttemptSpent()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        var on = true;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                on = false;
                return Task.FromResult(Sent());
            });
        await using var services = BuildServices(sendingOn: () => on);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        Assert.Equal(3, rows.Count(r => r.Status == "Pending" && r.Attempts == 0));
    }

    // The runtime state is asked for again before each row, so a key removed while a pass is
    // running holds the rest of the batch instead of sending it through a mocked client. A key
    // replaced instead applies to the next row through the same call.
    [Fact]
    public async Task RemovingTheKeyMidBatch_HoldsTheRestOfTheBatch_WithNoAttemptSpent()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        var keyPresent = true;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                keyPresent = false;
                return Task.FromResult(Sent());
            });
        await using var services = BuildServices(keyPresent: () => keyPresent);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        Assert.Equal(3, rows.Count(r => r.Status == "Pending" && r.Attempts == 0));
    }

    [Fact]
    public async Task EveryRowAsksTheRuntimeForItsCurrentState_BeforeItIsSent()
    {
        await SeedSendAsync(watchers: 3);
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Sent()));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(3);
        await services.GetRequiredService<INotifyRuntime>()
            .Received(3).RefreshAsync(Arg.Any<CancellationToken>());
    }

    // A batch starts no new row once it has run for half the lease. The rows it did not reach go
    // back with no attempt spent, long before another worker could take them as abandoned.
    [Fact]
    public async Task ABatchThatRunsForHalfTheLease_StopsAndGivesTheRestBack()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                clock.Advance(TimeSpan.FromMinutes(3));
                return Task.FromResult(Sent());
            });
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(2);
        var rows = await RowsAsync(sendId);
        Assert.Equal(2, rows.Count(r => r.Status == "Sent"));
        Assert.Equal(2, rows.Count(r => r.Status == "Pending" && r.Attempts == 0));
    }

    [Fact]
    public async Task AWorkerThatStoppedPartWay_IsResumed_WithoutSendingTheSentRowsAgain()
    {
        var sendId = await SeedSendAsync(watchers: 10);
        List<Guid> alreadySentIds, abandonedIds, ordinaryPendingIds;
        await using (var ctx = fixture.CreateContext())
        {
            var rows = await ctx.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId).ToListAsync();
            var now = DateTime.UtcNow;
            for (var i = 0; i < 4; i++)
            {
                rows[i].Status = "Sent";
                rows[i].SentAtUtc = now;
                rows[i].NotifyMessageId = $"already-sent-{i}";
            }
            for (var i = 4; i < 7; i++)
            {
                rows[i].Status = "Sending";
                rows[i].Attempts = 1;
                rows[i].ClaimedAtUtc = now.AddMinutes(-11);
            }
            alreadySentIds = rows.Take(4).Select(r => r.Id).ToList();
            abandonedIds = rows.Skip(4).Take(3).Select(r => r.Id).ToList();
            ordinaryPendingIds = rows.Skip(7).Take(3).Select(r => r.Id).ToList();
            await ctx.SaveChangesAsync();
        }

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(6, processed);
        await _mailer.Received(6).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        await using var verify = fixture.CreateContext();
        var final = await verify.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).ToListAsync();
        Assert.Equal(10, final.Count(r => r.Status == "Sent"));
        // The 4 rows already Sent before this pass ran were never touched by it — the claim excludes
        // Sent rows outright, so their attempt count is exactly what it was when the test seeded them.
        Assert.All(final.Where(r => alreadySentIds.Contains(r.Id)), r => Assert.Equal(0, r.Attempts));
        // The 3 abandoned rows had already used one attempt before this pass, so resuming them makes
        // two. The 3 ordinary Pending rows are claimed here for the first time, so they make one.
        Assert.All(final.Where(r => abandonedIds.Contains(r.Id)), r => Assert.Equal(2, r.Attempts));
        Assert.All(final.Where(r => ordinaryPendingIds.Contains(r.Id)), r => Assert.Equal(1, r.Attempts));
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    // A row that stopped the worker too many times may have gone on any of those attempts, so
    // Notify is asked for it before it is failed. It is never sent again.
    [Fact]
    public async Task ARowAtTheAttemptCeiling_ThatNotifyDoesNotHave_IsFailedAfterTheLookup_AndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await LeaveAtTheCeilingByADeadWorkerAsync(sendId);

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(1, processed);
        await _lookup.Received(1).FindAcceptedAsync(
            sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>());
        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Equal("The worker stopped while sending this email too many times.", row.LastError);
        // A retry of this row asks Notify again before it sends.
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    [Fact]
    public async Task ARowAtTheAttemptCeiling_ThatNotifyHas_IsMarkedSent_AndNotSentAgain()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        _lookup.FindAcceptedAsync(sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        await LeaveAtTheCeilingByADeadWorkerAsync(sendId);

        await using var services = BuildServices();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
    }

    // No answer is not "not sent": the row waits for an answer rather than being failed.
    [Fact]
    public async Task ARowAtTheAttemptCeiling_WhoseLookupFails_IsNotFailed_AndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("connection refused"));
        await LeaveAtTheCeilingByADeadWorkerAsync(sendId);

        await using var services = BuildServices();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    // A row that a worker failed on too many times with an unexpected error reaches the ceiling
    // through the queue, not through a dead worker. Notify is asked for it all the same.
    [Fact]
    public async Task ARowQueuedAtTheAttemptCeiling_IsLookedUp_AndNeverSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Attempts, 5));
        }

        await using var services = BuildServices();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.Received(1).FindAcceptedAsync(
            sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>());
        await MailerReceivedAsync(0);
        Assert.Equal("Failed", (await RowAsync(sendId)).Status);
    }

    private async Task LeaveAtTheCeilingByADeadWorkerAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 5)
                .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
    }

    [Fact]
    public async Task ASecondDrainSendsNothingMore()
    {
        // Idempotence at the level that matters: running the loop twice must not email anybody
        // twice, which is what the claim's status transition buys.
        await SeedSendAsync(watchers: 2);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        _mailer.ClearReceivedCalls();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Empty(_mailer.ReceivedCalls());
    }

    // ── Stopping mid-batch ──────────────────────────────────────────────────

    [Fact]
    public async Task ADrainAfterAStop_SendsNothing()
    {
        var sendId = await SeedSendAsync(watchers: 3);
        await using (var ctx = fixture.CreateContext())
        {
            await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
        }

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(0, processed);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task EachDrainSettlesStoppedSendsFirst()
    {
        // A row re-queued to Pending on a stopped send by a race elsewhere must not be sent — the
        // settle sweep at the top of every pass catches it before the claim ever sees it.
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var ctx = fixture.CreateContext())
        {
            await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Pending"));
        }

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(0, processed);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
    }

    [Fact]
    public async Task AStopLandingMidBatch_SendsAtMostOneMoreEmailPerWorker()
    {
        // The per-row cancellation check inside the drain (as opposed to the settle sweep at the
        // top of the next pass) is what bounds a stop's damage to the one email a worker had
        // already started when the stop landed. Every other stop test here cancels before the
        // claim, so the send is excluded from the claim outright and this check is never reached —
        // deleting it would leave the rest of the suite green.
        var sendId = await SeedSendAsync(watchers: 5);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                started.TrySetResult();
                await release.Task;
                return new NotifySendOutcome { Succeeded = true, MessageId = "notify-abc" };
            });

        await using var services = BuildServices();
        var runTask = NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        try
        {
            // A regression that stops the drain before the first send (a claim returning nothing,
            // a suppression or template skip landing first, a DI change) would otherwise hang this
            // test until the CI job's own timeout, with nothing pointing at the cause.
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                Assert.Fail("The drain never reached the mailer within 30 seconds.");
            }

            await using (var ctx = fixture.CreateContext())
            {
                await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
            }
        }
        finally
        {
            release.SetResult();
        }

        await runTask;

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
        Assert.Equal(4, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId
                           && r.Status == "Skipped" && r.SkipReason == "SendCancelled"));
    }

    [Fact]
    public async Task AStoppedSend_MintsNoUnsubscribeTokens_ForRowsItSkips()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        var subscriberIds = _subscriberIds.ToList();
        await using (var ctx = fixture.CreateContext())
        {
            await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
        }

        await using var services = BuildServices();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => subscriberIds.Contains(t.SubscriberId)));
    }

    // ── The send-rate budget ────────────────────────────────────────────────

    [Fact]
    public async Task ADrainThatExhaustsTheBudget_StopsBeforeTheWholeBatch()
    {
        // The configured rate reaches the claim: 3 watchers, a limit of 1, so only the first is
        // claimed and sent this pass.
        var sendId = await SeedSendAsync(watchers: 3);
        await using var services = BuildServices(sendsPerMinute: 1);

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(1, processed);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Sent"));
        Assert.Equal(2, await verify.NotificationSendRecipients
            .CountAsync(r => r.NotificationSendId == sendId && r.Status == "Pending"));
    }

    [Theory]
    [InlineData(true, false, 5)]   // budget exhausted wins even over a full batch
    [InlineData(false, true, 1)]   // a full, unthrottled batch means more work is waiting
    [InlineData(false, false, 30)] // nothing left, and the budget was not the reason
    public void NextInterval_ChoosesTheCadenceFromTheClaim(bool budgetExhausted, bool full, int expectedSeconds)
    {
        var recipients = full
            ? Enumerable.Range(0, 50).Select(_ => new ClaimedRecipient
            {
                RecipientId = Guid.NewGuid(), SendId = Guid.NewGuid(), SubscriberId = Guid.NewGuid(),
                Email = "x@school.test", Kind = "PageChanged", Attempts = 1
            }).ToList()
            : [];
        var claim = new OutboxClaim(recipients, budgetExhausted);

        var interval = NotificationOutboxJob.NextInterval(claim, intervalOverride: null);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), interval);
    }

    [Fact]
    public void NextInterval_AnExplicitOverride_AlwaysWins()
    {
        var claim = new OutboxClaim([], true);

        var interval = NotificationOutboxJob.NextInterval(claim, TimeSpan.FromMilliseconds(10));

        Assert.Equal(TimeSpan.FromMilliseconds(10), interval);
    }

    [Fact]
    public async Task ASendKeepsItsWords_WhenTheTemplatesWindowEndsPartWayThrough()
    {
        await using var ctx = fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(_templateId, "V1 subject", "V1 body [link]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");
        var v1 = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);

        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        var sendId = (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            _pageId, "Exclusions guidance has changed", v1.Id, "editor", "page-change"))!.Value;

        // End v1's window and publish v2 before the drain runs — the recipient row already records
        // v1.Id, and that must be what gets rendered whatever the window says by drain time.
        await TemplateWindowTestHelper.EndWindowAsync(templates, _templateId, v1.VersionId, v1.PublishFromUtc);
        await templates.GetOrCreateDraftAsync(_templateId, "admin");
        await templates.SaveDraftAsync(_templateId, "V2 subject", "V2 body [link]({{UnsubscribeUrl}})", "admin");
        await templates.PublishDraftAsync(_templateId, "admin");

        await using var services = BuildServices();
        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(1, processed);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Is<string>(body => body.Contains("V1 body")),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        await using var verify = fixture.CreateContext();
        Assert.Equal("Sent", (await verify.NotificationSendRecipients
            .SingleAsync(r => r.NotificationSendId == sendId)).Status);
    }

    [Fact]
    public async Task ADrainStampsEachEmailAsSentByWhoStartedTheSend()
    {
        await SeedSendAsync(watchers: 2);
        var seen = new List<string?>();
        _mailer.SendRenderedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(EmailLogSentByScope.Current);
                return new NotifySendOutcome { Succeeded = true, MessageId = "notify-abc" };
            });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        // SeedSendAsync starts the send as "editor".
        Assert.Equal(2, seen.Count);
        Assert.All(seen, s => Assert.Equal("editor", s));
        Assert.Null(EmailLogSentByScope.Current);
    }

    private async Task<NotificationSendRecipient> OnlyRecipientAsync(Guid sendId)
    {
        await using var verify = fixture.CreateContext();
        return await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
    }

    // One poisonous recipient must not stall the rest of the pass: the one that throws is backed
    // off for another try and the others still go out.
    [Fact]
    public async Task ARecipientWhoseSendThrows_IsMarkedRetryable_AndTheOthersStillSend()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        var calls = 0;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1
                ? throw new InvalidOperationException("notify exploded")
                : Task.FromResult(new NotifySendOutcome { Succeeded = true, MessageId = "notify-abc" }));
        await using var services = BuildServices();

        var processed = await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(2, processed);
        Assert.Equal(2, calls);
        await using var verify = fixture.CreateContext();
        var rows = await verify.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId).ToListAsync();
        var sent = Assert.Single(rows, r => r.Status == "Sent");
        var failed = Assert.Single(rows, r => r.Status == "Pending");
        Assert.NotEqual(sent.Id, failed.Id);
        Assert.NotNull(failed.NextAttemptAtUtc);
        Assert.Contains("notify exploded", failed.LastError);
    }

    // Notify accepted the email, then recording it failed (for example a short database outage).
    // The row must not go back to Pending, because the next attempt would email the person again.
    [Fact]
    public async Task WhenRecordingASentEmailFailsOnce_ItIsRecordedOnTheSecondTry_AndNotRetried()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices(markSentFailures: 1);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Sent", row.Status);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenRecordingASentEmailKeepsFailing_TheRowIsNotPutBackToPending()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(markSentFailures: 5, logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Sending", row.Status);
        Assert.True(logger.Errors > 0);
    }

    [Fact]
    public async Task ARecipientWithNoTemplateVersion_IsSkippedAsNoTemplate_AndNothingIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailTemplateVersionId, (Guid?)null));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("NoTemplate", row.SkipReason);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task ARecipientWithNoPageId_IsSkippedAsNoTemplate_AndNothingIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.PageNodeId, (Guid?)null));
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("NoTemplate", row.SkipReason);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task APageDeletedAfterQueueing_IsSkippedAsPageRemoved_WithNoTokenMintedAndNothingSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        _pageNodes.GetNodeByIdAsync(_pageId).Returns((PageNodeDto?)null);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("PageRemoved", row.SkipReason);
        Assert.Empty(_mailer.ReceivedCalls());
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => _subscriberIds.Contains(t.SubscriberId)));
    }

    // The page was unpublished after the send was queued. The page still exists, but a link to it
    // would return 404, so nothing goes out, and the summary emails already skip such a page.
    [Fact]
    public async Task APageUnpublishedAfterTheSendWasQueued_IsSkippedAsPageUnpublished_AndNothingIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        _pageNodes.IsPublishedAsync(_pageId).Returns(false);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var rows = await RowsAsync(sendId);
        Assert.All(rows, r =>
        {
            Assert.Equal("Skipped", r.Status);
            Assert.Equal("PageUnpublished", r.SkipReason);
        });
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task ARenderThatReturnsNothing_IsSkippedAsTemplateMissing_AndNothingIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var templates = Substitute.For<IEmailTemplateService>();
        templates.RenderVersionByIdAsync(
                Arg.Any<Guid>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
        await using var services = BuildServices(templates: templates);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("TemplateMissing", row.SkipReason);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task ARenderWithARejectedLink_FailsTheRecipientForGood_NamingTheLink_AndNothingIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var templates = Substitute.For<IEmailTemplateService>();
        templates.RenderVersionByIdAsync(
                Arg.Any<Guid>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate
            {
                Subject = "s", Body = "b", RejectedLinks = ["https://elsewhere.example/page"]
            });
        await using var services = BuildServices(templates: templates);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await OnlyRecipientAsync(sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.NextAttemptAtUtc);
        Assert.Contains("https://elsewhere.example/page", row.LastError);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    // ── An unexpected failure on a row that may already be at Notify ────────

    // A template whose render throws for one recipient must not stall the batch. The row is backed
    // off with a masked error, and it keeps the send's reference, so its next attempt asks Notify
    // before it sends.
    [Fact]
    public async Task ARenderThatThrowsForOneRecipient_BacksThatRowOff_KeepsTheReference_AndTheOtherIsSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        var templates = Substitute.For<IEmailTemplateService>();
        var calls = 0;
        templates.RenderVersionByIdAsync(
                Arg.Any<Guid>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 1
                ? throw new InvalidOperationException($"render failed for {LeakedAddress}")
                : Task.FromResult<RenderedTemplate?>(new RenderedTemplate { Subject = "s", Body = "b" }));
        await using var services = BuildServices(templates: templates);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        var backedOff = Assert.Single(rows, r => r.Status == "Pending");
        Assert.Equal(1, backedOff.Attempts);
        Assert.NotNull(backedOff.NextAttemptAtUtc);
        Assert.NotNull(backedOff.LastError);
        Assert.DoesNotContain(LeakedAddress, backedOff.LastError);
        Assert.Equal(sendId.ToString(), backedOff.UnconfirmedClientReference);
    }

    // The mailer timed out, then the write that records it failed once. The catch-all must still
    // store the reference, or the next pass sends the email again without asking Notify.
    [Fact]
    public async Task WhenRecordingAnUnclearSendFails_TheNextPassAsksNotifyInsteadOfSendingAgain()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("timed out"));
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices(markUnavailableFailures: 1);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        Assert.Equal(sendId.ToString(), (await RowAsync(sendId)).UnconfirmedClientReference);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        await _lookup.ReceivedWithAnyArgs(1).FindAcceptedAsync(default!, default!, default);
        Assert.Equal("Sent", (await RowAsync(sendId)).Status);
    }

    // A refused key found on a send is a hold, not a row's fault. Giving the row back can fail
    // too; the outbox is still paused.
    [Fact]
    public async Task ARejectedKey_WhenGivingTheRowBackFails_StillHoldsTheOutbox()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        MailerAnswersWith(KeyRejected);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using var services = BuildServices(clock: clock, releaseFails: true);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.True(await IsPausedAsync(clock));
        await MailerReceivedAsync(1);
        Assert.Equal(2, (await RowsAsync(sendId)).Count);
    }

    // The loop must outlive a bad pass: the rows are still in the table, and a dead loop would
    // silently stop every notification.
    [Fact]
    public async Task ExecuteAsync_APassThatThrows_IsLogged_AndTheLoopRunsAnotherPass()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        var attempts = 0;
        scopes.CreateScope().Returns(_ =>
        {
            Interlocked.Increment(ref attempts);
            throw new InvalidOperationException("scope failed");
        });
        var logger = new ErrorCountingLogger();
        var job = new NotificationOutboxJob(scopes, logger, TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref attempts) < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();
        await job.StopAsync(CancellationToken.None);

        Assert.True(attempts >= 2, "the loop should run another pass after one throws");
        Assert.True(logger.Errors >= 2);
    }

    [Fact]
    public async Task ExecuteAsync_CancellationStopsTheLoop_WithoutLoggingAnError()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ => throw new InvalidOperationException("scope failed"));
        var logger = new ErrorCountingLogger();
        var job = new NotificationOutboxJob(scopes, logger, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource();
        await job.StartAsync(cts.Token);
        // The first pass throws and is logged, then the loop sleeps for an hour.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (logger.Errors < 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await cts.CancelAsync();

        await job.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(job.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(1, logger.Errors);
    }

    private sealed class ErrorCountingLogger : ILogger<NotificationOutboxJob>
    {
        private int _errors;
        private int _warnings;
        public int Errors => Volatile.Read(ref _errors);
        public int Warnings => Volatile.Read(ref _warnings);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Interlocked.Increment(ref _errors);
            if (logLevel == LogLevel.Warning) Interlocked.Increment(ref _warnings);
        }
    }

    // ── An unclear failure: Notify may already have the email ───────────────

    private void MailerAnswers(params Func<NotifySendOutcome>[] outcomes)
    {
        var calls = outcomes.Select<Func<NotifySendOutcome>, Func<NSubstitute.Core.CallInfo, Task<NotifySendOutcome>>>(
            o => _ => Task.FromResult(o())).ToArray();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(calls[0], calls[1..]);
    }

    private static NotifySendOutcome Unclear() =>
        new() { Succeeded = false, Error = "Status code 503", Retryable = true };

    private static NotifySendOutcome Sent() => new() { Succeeded = true, MessageId = "notify-abc" };

    private Task MailerReceivedAsync(int times) =>
        _mailer.Received(times).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    private async Task MakeDueAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAtUtc, DateTime.UtcNow.AddMinutes(-1)));
    }

    private async Task<NotificationSendRecipient> RowAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
    }

    private async Task<string> EmailOfAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .Select(r => r.Subscriber!.EmailNormalised).SingleAsync();
    }

    [Fact]
    public async Task AnUnclearFailure_StoresTheReferenceThatAttemptUsed()
    {
        MailerAnswers(Unclear);
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), sendId.ToString(), Arg.Any<CancellationToken>());
    }

    // The mailer reports a failure, but anything it throws after Notify was called is unclear too.
    [Fact]
    public async Task ASendThatThrows_IsAnUnclearFailureToo()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("timed out"));
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    // A 4xx means Notify refused the email. There is nothing to find, so the retry sends at once.
    [Fact]
    public async Task A4xx_IsNeverLookedUp()
    {
        MailerAnswers(
            () => new NotifySendOutcome { Succeeded = false, Error = "Status code 429", Retryable = true, NotSent = true },
            Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        Assert.Null((await RowAsync(sendId)).UnconfirmedClientReference);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.DidNotReceiveWithAnyArgs().FindAcceptedAsync(default!, default!, default);
        await MailerReceivedAsync(2);
        Assert.Equal("Sent", (await RowAsync(sendId)).Status);
    }

    [Fact]
    public async Task AnEmailNotifyHas_IsMarkedSentAndNotSentAgain_AndItsLinksStayLive()
    {
        MailerAnswers(Unclear, Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        var email = await EmailOfAsync(sendId);
        _lookup.FindAcceptedAsync(sendId.ToString(), email, Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        // The mailer is a substitute here, so the failed attempt's log row is written by hand.
        await services.GetRequiredService<IEmailLog>().RecordAsync(new EmailLogRecord(
            EmailLogSource.Module, "Generic", email, "Subject", null, new Dictionary<string, object?>(),
            sendId.ToString(), null, EmailLogOutcome.Failed, "Status code 503", null));
        var tokensAfterFirstAttempt = await CountLiveAsync();
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
        Assert.Null(row.UnconfirmedClientReference);
        // The status reconciler records the delivery status, with any suppression it brings.
        Assert.Null(row.DeliveryStatus);
        Assert.True(tokensAfterFirstAttempt > 0);
        Assert.Equal(tokensAfterFirstAttempt, await CountLiveAsync());

        await using var verify = fixture.CreateContext();
        var logged = await verify.EmailLogEntries.SingleAsync(e => e.ClientReference == sendId.ToString());
        Assert.Equal("Sent", logged.Outcome);
        Assert.Equal("notify-found", logged.NotifyMessageId);
    }

    [Fact]
    public async Task AnEmailNotifyDoesNotHave_IsSentAsUsual()
    {
        MailerAnswers(Unclear, Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.Received(1).FindAcceptedAsync(
            sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>());
        await MailerReceivedAsync(2);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-abc", row.NotifyMessageId);
        Assert.Null(row.UnconfirmedClientReference);
    }

    // A second unclear failure keeps the row marked, so the attempt after it looks again.
    [Fact]
    public async Task AnEmailNotifyDoesNotHave_ThatFailsUnclearlyAgain_StaysMarked()
    {
        MailerAnswers(Unclear, Unclear);
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(sendId.ToString(), (await RowAsync(sendId)).UnconfirmedClientReference);
    }

    // A refusal after Notify was asked keeps the earlier reference: Notify may still list the
    // first email later, so the attempt after the refusal asks again before it sends.
    [Fact]
    public async Task AnEmailNotifyDoesNotHave_ThatIsThenRefused_StaysMarked()
    {
        MailerAnswers(
            Unclear,
            () => new NotifySendOutcome { Succeeded = false, Error = "Status code 429", Retryable = true, NotSent = true });
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    // The email log is a record, not the outcome. A failure to update it leaves the row sent and
    // is not treated as a failed row.
    [Fact]
    public async Task AnEmailNotifyHas_WhenTheEmailLogCannotBeUpdated_IsStillSentOnce()
    {
        MailerAnswers(Unclear, Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        var email = await EmailOfAsync(sendId);
        _lookup.FindAcceptedAsync(sendId.ToString(), email, Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        var emailLog = Substitute.For<IEmailLog>();
        emailLog.MarkFoundSentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("log unavailable"));
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(logger: logger, emailLog: emailLog);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        var errorsBefore = logger.Errors;
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
        Assert.Equal(errorsBefore, logger.Errors);
    }

    [Fact]
    public async Task ALookupThatFails_BacksOffWithoutSending()
    {
        MailerAnswers(Unclear, Sent);
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotifyStatusUnavailableException());
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        var tokensBefore = await CountLiveAsync();
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.True(row.NextAttemptAtUtc > DateTime.UtcNow);
        // Neither the unclear send nor the failed lookup spends an attempt.
        Assert.Equal(0, row.Attempts);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
        Assert.Contains("GOV.UK Notify", row.LastError);
        Assert.Equal(tokensBefore, await CountLiveAsync());
    }

    // A stop part-way through the lookup is not a failed lookup: the row is left for its lease.
    [Fact]
    public async Task ACancellationDuringTheLookup_SendsNothing_AndKeepsTheReference()
    {
        MailerAnswers(Unclear, Sent);
        using var cts = new CancellationTokenSource();
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<NotifyAcceptedMessage?>>(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });
        var sendId = await SeedSendAsync(watchers: 1);
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        var warningsBefore = logger.Warnings;
        var errorsBefore = logger.Errors;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => NotificationOutboxJob.RunOnceAsync(services, cts.Token));
        Assert.Equal(warningsBefore, logger.Warnings);
        Assert.Equal(errorsBefore, logger.Errors);

        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Sending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
        Assert.DoesNotContain("GOV.UK Notify", row.LastError ?? string.Empty);
    }

    // A worker that dies while it holds a row leaves the row Sending with no stored reference.
    // Notify may already have that email, so the claim after the lease asks Notify first.
    private async Task LeaveSendingByADeadWorkerAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
    }

    [Fact]
    public async Task AFirstAttempt_IsNeverLookedUp()
    {
        MailerAnswers(Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.DidNotReceiveWithAnyArgs().FindAcceptedAsync(default!, default!, default);
        await MailerReceivedAsync(1);
        Assert.Equal("Sent", (await RowAsync(sendId)).Status);
    }

    [Fact]
    public async Task AReclaimedRow_ThatNotifyHas_IsMarkedSentAndNotSentAgain()
    {
        MailerAnswers(Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        var email = await EmailOfAsync(sendId);
        _lookup.FindAcceptedAsync(sendId.ToString(), email, Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        await LeaveSendingByADeadWorkerAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
        Assert.Equal(2, row.Attempts);
    }

    [Fact]
    public async Task AReclaimedRow_ThatNotifyDoesNotHave_IsSent()
    {
        MailerAnswers(Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        await LeaveSendingByADeadWorkerAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.Received(1).FindAcceptedAsync(
            sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>());
        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-abc", row.NotifyMessageId);
    }

    // The email goes to the address the claim stored. If the subscriber has since moved to another
    // address, the link in that email must still be stamped with the address that received it, or
    // the old mailbox's unsubscribe link would act on the new address.
    [Fact]
    public async Task AReclaimedRow_WhoseSubscriberMoved_GetsALinkStampedWithTheAddressItWasSentTo()
    {
        MailerAnswers(Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        var oldEmail = await EmailOfAsync(sendId);
        await LeaveSendingByADeadWorkerAsync(sendId);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.SentToEmail, oldEmail));
            await ctx.Subscribers.Where(s => s.Id == _subscriberIds[0])
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.EmailNormalised, $"moved-{Guid.NewGuid():N}@school.test"));

            // A second account still follows the page at the old address, so the email is still
            // wanted there and goes to it.
            var otherId = Guid.NewGuid();
            _subscriberIds.Add(otherId);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = otherId, UserSub = $"dsi-{otherId:N}", EmailNormalised = oldEmail,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = otherId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var call = _mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var match = System.Text.RegularExpressions.Regex.Match(
            (string)call.GetArguments()[2]!, @"/notifications/unsubscribe/([A-Za-z0-9_-]+)");
        Assert.True(match.Success);
        var hash = SubscriberTokenService.HashForLookup(match.Groups[1].Value);
        await using var verify = fixture.CreateContext();
        var stamped = await verify.SubscriberTokens.Where(t => t.TokenHash == hash)
            .Select(t => t.EmailNormalised).SingleAsync();
        Assert.Equal(oldEmail, stamped);
    }

    // The row goes back to Pending, so it keeps the reference: the attempt after it asks again
    // rather than sending.
    [Fact]
    public async Task AReclaimedRow_WhoseLookupFails_BacksOffAndAsksAgainNextTime()
    {
        MailerAnswers(Sent);
        var sendId = await SeedSendAsync(watchers: 1);
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => Task.FromException<NotifyAcceptedMessage?>(new NotifyStatusUnavailableException()),
                _ => Task.FromResult<NotifyAcceptedMessage?>(new NotifyAcceptedMessage("notify-found", "delivered")));
        await LeaveSendingByADeadWorkerAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.True(row.NextAttemptAtUtc > DateTime.UtcNow);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
        Assert.Contains("GOV.UK Notify", row.LastError);

        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
    }

    // End to end through the real mailer and the real lookup: the send times out, Notify turns out
    // to have the email, and the person gets it once.
    [Fact]
    public async Task ATimeoutThenALookupThatFindsTheEmail_SendsExactlyOnce()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var email = await EmailOfAsync(sendId);

        var notify = Substitute.For<INotifyEmailClient>();
        notify.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>())
            .ThrowsAsync(new TaskCanceledException("The request timed out."));
        var status = Substitute.For<INotifyDeliveryStatusClient>();
        status.GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage(
                [new NotifyMessageStatus("notify-accepted", "sending", null, email)], HasMore: false));
        var channel = new NotifyChannel(notify, status, false, null, Guid.NewGuid().ToString(), null);
        await using var services = BuildServices(notifyChannel: channel);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await notify.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>());
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-accepted", row.NotifyMessageId);

        await using var verify = fixture.CreateContext();
        var logged = await verify.EmailLogEntries.SingleAsync(e => e.ClientReference == sendId.ToString());
        Assert.Equal("Sent", logged.Outcome);
        Assert.Equal("notify-accepted", logged.NotifyMessageId);
    }

    // A 5xx can arrive after Notify accepted the email. The mailer reports it as retryable and not
    // "never sent", so the next drain asks Notify by reference first. It finds the email, so the
    // person gets it once.
    [Fact]
    public async Task AServerErrorAfterNotifyAcceptedTheEmail_IsFoundByReference_AndSentExactlyOnce()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var email = await EmailOfAsync(sendId);

        var notify = Substitute.For<INotifyEmailClient>();
        notify.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(
                "Status code 500. Exception: Internal server error"));
        var status = Substitute.For<INotifyDeliveryStatusClient>();
        status.GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage(
                [new NotifyMessageStatus("notify-accepted", "sending", null, email)], HasMore: false));
        var channel = new NotifyChannel(notify, status, false, null, Guid.NewGuid().ToString(), null);
        await using var services = BuildServices(notifyChannel: channel);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var afterTheError = await RowAsync(sendId);
        Assert.Equal("Pending", afterTheError.Status);
        Assert.Equal(sendId.ToString(), afterTheError.UnconfirmedClientReference);

        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await notify.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>());
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-accepted", row.NotifyMessageId);
    }

    // Same 5xx, but Notify has no email under the reference, so it never took it. The row is sent
    // once more, under the same reference, so a later lookup still finds that one email.
    [Fact]
    public async Task AServerErrorNotifyDidNotAccept_IsSentOnceMore_WithTheSameReference()
    {
        var sendId = await SeedSendAsync(watchers: 1);

        var notify = Substitute.For<INotifyEmailClient>();
        notify.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>())
            .Returns(
                _ => Task.FromException<NotifySendResult>(new global::Notify.Exceptions.NotifyClientException(
                    "Status code 503. Exception: Service unavailable")),
                _ => Task.FromResult(new NotifySendResult { Id = "notify-second" }));
        var status = Substitute.For<INotifyDeliveryStatusClient>();
        status.GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage([], HasMore: false));
        var channel = new NotifyChannel(notify, status, false, null, Guid.NewGuid().ToString(), null);
        await using var services = BuildServices(notifyChannel: channel);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        Assert.Equal("Pending", (await RowAsync(sendId)).Status);

        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await notify.Received(2).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(), sendId.ToString(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>());
        await status.Received().GetEmailStatusesByReferenceAsync(sendId.ToString(), null, Arg.Any<CancellationToken>());
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-second", row.NotifyMessageId);
    }

    // ── GOV.UK Notify unavailable, or the key refused ─────────────────────

    private static NotifySendOutcome RateLimited() =>
        new() { Succeeded = false, Error = "Status code 429", Retryable = true, NotSent = true };

    private static NotifySendOutcome KeyRejected() =>
        new() { Succeeded = false, Error = "Status code 403", Retryable = false, NotSent = true, KeyRejected = true };

    private async Task<List<NotificationSendRecipient>> RowsAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId).ToListAsync();
    }

    private async Task<bool> IsPausedAsync(TimeProvider clock)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationOutbox(ctx, clock).IsPausedAsync();
    }

    private void MailerAnswersWith(Func<NotifySendOutcome> answer) =>
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(answer()));

    // The scenario the outbox must survive: Notify is down for twenty minutes, with 5xx answers and
    // timeouts. No row is failed, the drain stops hammering Notify while it is down, and every
    // email goes once Notify is back.
    [Fact]
    public async Task ANotifyOutageOfTwentyMinutes_FailsNoRow_AndEveryRowSendsAfterRecovery()
    {
        var sendId = await SeedSendAsync(watchers: 10);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        var down = true;
        var calls = 0;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (!down) return Task.FromResult(Sent());
                calls++;
                return calls % 2 == 0
                    ? Task.FromException<NotifySendOutcome>(new TimeoutException("timed out"))
                    : Task.FromResult(Unclear());
            });
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (!down) return Task.FromResult<NotifyAcceptedMessage?>(null);
                calls++;
                return Task.FromException<NotifyAcceptedMessage?>(new HttpRequestException("503"));
            });
        await using var services = BuildServices(clock: clock);

        for (var minute = 0; minute < 20; minute++)
        {
            await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
            Assert.DoesNotContain(await RowsAsync(sendId), r => r.Status == "Failed");
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        // Three calls to find the outage, then a pause: a few probes in twenty minutes, not one
        // call for every row on every pass.
        Assert.InRange(calls, 3, 15);

        down = false;
        for (var minute = 0; minute < 120 && (await RowsAsync(sendId)).Any(r => r.Status != "Sent"); minute++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        }

        Assert.All(await RowsAsync(sendId), r => Assert.Equal("Sent", r.Status));
    }

    // A 429 is Notify's rate or daily limit. It can last until midnight, so it must not use up
    // the rows' attempts.
    [Fact]
    public async Task A429StormOfTwoHours_FailsNoRow_AndTheRowsSendAfterIt()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        var limited = true;
        MailerAnswersWith(() => limited ? RateLimited() : Sent());
        await using var services = BuildServices(clock: clock);

        for (var step = 0; step < 24; step++)
        {
            await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
            Assert.DoesNotContain(await RowsAsync(sendId), r => r.Status == "Failed");
            clock.Advance(TimeSpan.FromMinutes(5));
        }

        limited = false;
        for (var step = 0; step < 24 && (await RowsAsync(sendId)).Any(r => r.Status != "Sent"); step++)
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        }

        Assert.All(await RowsAsync(sendId), r => Assert.Equal("Sent", r.Status));
    }

    [Fact]
    public async Task ThreeUnavailableAnswersInARow_PauseTheOutbox_AndReleaseTheRestWithoutSpendingAnAttempt()
    {
        var sendId = await SeedSendAsync(watchers: 5);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        MailerAnswersWith(Unclear);
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(clock: clock, logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(3);
        Assert.True(await IsPausedAsync(clock));
        Assert.True(logger.Warnings >= 1);
        var rows = await RowsAsync(sendId);
        Assert.All(rows, r => Assert.Equal("Pending", r.Status));
        Assert.All(rows, r => Assert.Equal(0, r.Attempts));
        Assert.Equal(3, rows.Count(r => r.UnconfirmedClientReference == sendId.ToString()));
        Assert.Equal(2, rows.Count(r => r.UnconfirmedClientReference is null && r.NextAttemptAtUtc is null));

        // Paused: the next pass asks Notify nothing.
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MailerReceivedAsync(3);

        // The pause ends on its own.
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(await IsPausedAsync(clock));
    }

    // One bad answer among good ones is not an outage.
    [Fact]
    public async Task UnavailableAnswersBrokenUpBySends_DoNotPauseTheOutbox()
    {
        var sendId = await SeedSendAsync(watchers: 6);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        MailerAnswers(Unclear, Unclear, Sent, Unclear, Unclear, Sent);
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(6);
        Assert.False(await IsPausedAsync(clock));
        Assert.Equal(2, (await RowsAsync(sendId)).Count(r => r.Status == "Sent"));
    }

    // With no key at all there is no status client, so the lookup cannot run. That is not an
    // outage at Notify, so it does not pause the outbox.
    [Fact]
    public async Task LookupsThatCannotRunWithoutAKey_DoNotPauseTheOutbox()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.UnconfirmedClientReference, sendId.ToString()));
        }
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotifyStatusUnavailableException());
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.ReceivedWithAnyArgs(4).FindAcceptedAsync(default!, default!, default);
        Assert.False(await IsPausedAsync(clock));
        Assert.All(await RowsAsync(sendId), r => Assert.Equal("Pending", r.Status));
    }

    [Fact]
    public async Task ARejectedKey_FailsNoRow_HoldsTheOutbox_AndLogsAnError()
    {
        var sendId = await SeedSendAsync(watchers: 3);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        var rejected = true;
        MailerAnswersWith(() => rejected ? KeyRejected() : Sent());
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(clock: clock, logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        // One call finds the refused key; the rest of the batch is not tried.
        await MailerReceivedAsync(1);
        Assert.True(logger.Errors >= 1);
        Assert.True(await IsPausedAsync(clock));
        var rows = await RowsAsync(sendId);
        Assert.All(rows, r => Assert.Equal("Pending", r.Status));
        Assert.All(rows, r => Assert.Equal(0, r.Attempts));

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MailerReceivedAsync(1);

        // The key is fixed. The hold ends on its own, and every row sends.
        rejected = false;
        clock.Advance(TimeSpan.FromMinutes(16));
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        Assert.All(await RowsAsync(sendId), r => Assert.Equal("Sent", r.Status));
    }

    // The time budget replaces the attempt count for an unavailable Notify. Past it, the row
    // is failed, and it keeps its reference so a retry still asks Notify first.
    [Fact]
    public async Task ARowStillUnavailablePastItsTimeBudget_IsFailed_AndKeepsItsReference()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.FirstFailedAtUtc, clock.GetUtcNow().UtcDateTime.AddHours(-73)));
        }
        MailerAnswersWith(Unclear);
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await RowAsync(sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    [Fact]
    public async Task ARowUnavailableInsideItsTimeBudget_BacksOff_AndIsNotFailed()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        var now = clock.GetUtcNow().UtcDateTime;
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.FirstFailedAtUtc, now.AddHours(-71)));
        }
        MailerAnswersWith(RateLimited);
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        // The back-off grows with the time since the first failure, up to thirty minutes.
        Assert.Equal(now.AddMinutes(30), row.NextAttemptAtUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(now.AddHours(-71), row.FirstFailedAtUtc!.Value, TimeSpan.FromSeconds(1));
    }

    // The budget counts time with sending switched off too. When the lookup then says Notify does
    // not have the email, and Notify has not yet forgotten it, the row is sent as a fresh attempt
    // rather than failed without a single new try.
    [Fact]
    public async Task ARowPastItsTimeBudgetButInsideNotifysRetention_IsSentAgain_WhenNotifyDoesNotHaveIt()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.UnconfirmedClientReference, sendId.ToString())
                    .SetProperty(r => r.FirstFailedAtUtc, clock.GetUtcNow().UtcDateTime.AddHours(-96)));
        }
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.ReceivedWithAnyArgs(1).FindAcceptedAsync(default!, default!, default);
        await MailerReceivedAsync(1);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Null(row.FirstFailedAtUtc);
    }

    // An earlier attempt may have gone, but so long ago (past the seven days Notify keeps an
    // email) that a "not found" cannot be trusted. The row is looked up once more and never sent
    // again.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMaybeSentRowPastItsTimeBudget_IsLookedUp_AndNeverSentAgain(bool notifyHasIt)
    {
        var sendId = await SeedSendAsync(watchers: 1);
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.UnconfirmedClientReference, sendId.ToString())
                    .SetProperty(r => r.FirstFailedAtUtc, clock.GetUtcNow().UtcDateTime.AddDays(-8)));
        }
        if (notifyHasIt)
        {
            _lookup.FindAcceptedAsync(sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>())
                .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        }
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.ReceivedWithAnyArgs(1).FindAcceptedAsync(default!, default!, default);
        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal(notifyHasIt ? "Sent" : "Failed", row.Status);
        if (!notifyHasIt) Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    // A refused key on the lookup is the same as on a send: hold, fail nothing, spend nothing.
    [Fact]
    public async Task ARejectedKeyOnTheLookup_FailsNoRow_HoldsTheOutbox_AndKeepsTheReference()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.UnconfirmedClientReference, sendId.ToString()));
        }
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotifyKeyRejectedException(new InvalidOperationException("Status code 403")));
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(clock: clock, logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.ReceivedWithAnyArgs(1).FindAcceptedAsync(default!, default!, default);
        await MailerReceivedAsync(0);
        Assert.True(logger.Errors >= 1);
        Assert.True(await IsPausedAsync(clock));
        var rows = await RowsAsync(sendId);
        Assert.All(rows, r => Assert.Equal("Pending", r.Status));
        Assert.All(rows, r => Assert.Equal(0, r.Attempts));
        Assert.All(rows, r => Assert.Null(r.FirstFailedAtUtc));
        Assert.All(rows, r => Assert.Equal(sendId.ToString(), r.UnconfirmedClientReference));
    }

    // A skipped row says nothing about Notify, so it does not break a run of unavailable answers.
    [Fact]
    public async Task ASkippedRowBetweenUnavailableAnswers_DoesNotResetTheCount()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        // The claim takes rows oldest first, from every send in the database. Distinct times fix the
        // order, and the third row's address is suppressed, so the drain skips it between the
        // unavailable answers. The times are years back, so these rows come before any row another
        // test left waiting: the suite runs for longer than ten minutes, and a row left an earlier
        // test would otherwise be claimed first and take one of the three answers.
        await using (var ctx = fixture.CreateContext())
        {
            var ids = await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
                .Select(r => r.Id).ToListAsync();
            var start = DateTime.UtcNow.AddYears(-20);
            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                await ctx.NotificationSendRecipients.Where(r => r.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAtUtc, start.AddSeconds(i)));
            }
            var subscriberId = await ctx.NotificationSendRecipients
                .Where(r => r.Id == ids[2]).Select(r => r.SubscriberId!.Value).SingleAsync();
            await ctx.Subscribers.Where(x => x.Id == subscriberId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.SuppressedAtUtc, DateTime.UtcNow));
        }
        var clock = new SteppableTimeProvider(DateTimeOffset.UtcNow);
        MailerAnswersWith(Unclear);
        await using var services = BuildServices(clock: clock);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(3);
        Assert.True(await IsPausedAsync(clock));
        Assert.Single(await RowsAsync(sendId), r => r.Status == "Skipped");
    }

    // A shutdown is not a failure. The rows the worker had not started go back at once, with no
    // attempt spent, rather than waiting for their lease.
    [Fact]
    public async Task AShutdownPartWayThroughABatch_ReleasesTheRowsNotStarted_WithoutSpendingAnAttempt()
    {
        var sendId = await SeedSendAsync(watchers: 4);
        using var cts = new CancellationTokenSource();
        MailerAnswersWith(() =>
        {
            cts.Cancel();
            return Sent();
        });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, cts.Token);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        var released = rows.Where(r => r.Status != "Sent").ToList();
        Assert.Equal(3, released.Count);
        Assert.All(released, r => Assert.Equal("Pending", r.Status));
        Assert.All(released, r => Assert.Equal(0, r.Attempts));
    }

    // A release that fails must not hide why the pass stopped. The rows wait for their lease.
    [Fact]
    public async Task AShutdownWhoseReleaseFails_IsLogged_AndLeavesTheRowsForTheirLease()
    {
        var sendId = await SeedSendAsync(watchers: 3);
        using var cts = new CancellationTokenSource();
        MailerAnswersWith(() =>
        {
            cts.Cancel();
            return Sent();
        });
        var logger = new ErrorCountingLogger();
        await using var services = BuildServices(logger: logger, releaseFails: true);

        await NotificationOutboxJob.RunOnceAsync(services, cts.Token);

        Assert.True(logger.Warnings >= 1);
        Assert.Equal(2, (await RowsAsync(sendId)).Count(r => r.Status == "Sending"));
    }

    // A worker that is stopped in the middle of an email leaves only that row for its lease.
    [Fact]
    public async Task AShutdownDuringAnEmail_LeavesThatRowForItsLease_AndReleasesTheRest()
    {
        var sendId = await SeedSendAsync(watchers: 3);
        using var cts = new CancellationTokenSource();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<Task<NotifySendOutcome>>(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });
        await using var services = BuildServices();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => NotificationOutboxJob.RunOnceAsync(services, cts.Token));

        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sending");
        Assert.Equal(2, rows.Count(r => r.Status == "Pending" && r.Attempts == 0));
    }

    // Delegates to the real token service, except that ending the earlier preferences links throws
    // with the address in the message.
    private sealed class RevokeFailsTokens(SubscriberTokenService inner) : ISubscriberTokenService
    {
        public Task<string> MintAsync(
            Guid subscriberId, SubscriberTokenScope scope, Guid? pageNodeId = null, Guid? mailingListId = null,
            string? emailNormalised = null, PendingConfirmDetails? confirm = null,
            CancellationToken cancellationToken = default) =>
            inner.MintAsync(subscriberId, scope, pageNodeId, mailingListId, emailNormalised, confirm, cancellationToken);

        public Task<UnsubscribeTarget?> DescribeAsync(string token, CancellationToken cancellationToken = default) =>
            inner.DescribeAsync(token, cancellationToken);

        public Task<bool> RedeemAsync(string token, CancellationToken cancellationToken = default) =>
            inner.RedeemAsync(token, cancellationToken);

        public Task RevokeAsync(string token, CancellationToken cancellationToken = default) =>
            inner.RevokeAsync(token, cancellationToken);

        public Task RevokeEarlierPreferencesLinksAsync(
            IReadOnlyCollection<string> sentTokens, Guid sendId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException($"database unavailable for {LeakedAddress}");

        public Task RevokePreferencesLinksBeforeAsync(
            IReadOnlyCollection<string> sentTokens, CancellationToken cancellationToken = default) =>
            inner.RevokePreferencesLinksBeforeAsync(sentTokens, cancellationToken);
    }

    // Delegates to the real outbox, except that MarkSentAsync throws while failures are left.
    private sealed class MarkSentFailsOutbox(NotificationOutbox inner, int[] failuresLeft, bool releaseFails = false,
        bool markSentLost = false, int[]? unavailableFailuresLeft = null)
        : INotificationOutbox
    {
        public Task<Guid?> EnqueuePageChangeAsync(
            Guid pageNodeId, string subject, Guid? templateVersionId, string? userId, string? ruleKey,
            bool recipientCeilingConfirmed = false, Guid? pageNodeVersionId = null,
            CancellationToken cancellationToken = default) =>
            inner.EnqueuePageChangeAsync(pageNodeId, subject, templateVersionId, userId, ruleKey,
                recipientCeilingConfirmed, pageNodeVersionId, cancellationToken);

        public Task<OutboxClaim> ClaimAsync(int batchSize, int sendsPerMinute, CancellationToken cancellationToken = default) =>
            inner.ClaimAsync(batchSize, sendsPerMinute, cancellationToken);

        public Task<bool> RenewClaimAsync(ClaimedRecipient recipient, CancellationToken cancellationToken = default) =>
            inner.RenewClaimAsync(recipient, cancellationToken);

        public Task<ClaimedRecipient?> RecheckAsync(ClaimedRecipient recipient, CancellationToken cancellationToken = default) =>
            inner.RecheckAsync(recipient, cancellationToken);

        public Task<bool> MarkSentAsync(
            ClaimedRecipient recipient, string notifyMessageId, bool mocked, CancellationToken cancellationToken = default)
        {
            if (failuresLeft[0] > 0)
            {
                failuresLeft[0]--;
                throw new InvalidOperationException($"database unavailable for {LeakedAddress}");
            }

            // The claim ran out while the email was in flight: another worker holds the row.
            if (markSentLost) return Task.FromResult(false);

            return inner.MarkSentAsync(recipient, notifyMessageId, mocked, cancellationToken);
        }

        public Task<bool> MarkFailedAsync(
            ClaimedRecipient recipient, string error, bool retryable, string? clientReference = null,
            CancellationToken cancellationToken = default) =>
            inner.MarkFailedAsync(recipient, error, retryable, clientReference, cancellationToken);

        public Task<bool> MarkUnavailableAsync(
            ClaimedRecipient recipient, string error, string? clientReference,
            CancellationToken cancellationToken = default) =>
            unavailableFailuresLeft is { Length: > 0 } && unavailableFailuresLeft[0]-- > 0
                ? throw new InvalidOperationException($"database unavailable for {LeakedAddress}")
                : inner.MarkUnavailableAsync(recipient, error, clientReference, cancellationToken);

        public Task ReleaseAsync(IReadOnlyList<ClaimedRecipient> recipients, CancellationToken cancellationToken = default) =>
            releaseFails
                ? throw new InvalidOperationException($"database unavailable for {LeakedAddress}")
                : inner.ReleaseAsync(recipients, cancellationToken);

        public Task<int> CountWaitingAsync(CancellationToken cancellationToken = default) =>
            inner.CountWaitingAsync(cancellationToken);

        public Task<bool> IsPausedAsync(CancellationToken cancellationToken = default) =>
            inner.IsPausedAsync(cancellationToken);

        public Task PauseAsync(OutboxPauseReason reason, CancellationToken cancellationToken = default) =>
            inner.PauseAsync(reason, cancellationToken);

        public Task<SendRetryOutcome> RetryFailedAsync(
            Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
            inner.RetryFailedAsync(sendId, userId, cancellationToken);

        public Task<bool> MarkSkippedAsync(
            ClaimedRecipient recipient, string reason, CancellationToken cancellationToken = default) =>
            inner.MarkSkippedAsync(recipient, reason, cancellationToken);

        public Task<SendStopOutcome> CancelAsync(Guid sendId, string? userId, CancellationToken cancellationToken = default) =>
            inner.CancelAsync(sendId, userId, cancellationToken);

        public Task<bool> IsSendCancelledAsync(Guid sendId, CancellationToken cancellationToken = default) =>
            inner.IsSendCancelledAsync(sendId, cancellationToken);

        public Task<int> SettleAsync(CancellationToken cancellationToken = default) => inner.SettleAsync(cancellationToken);
    }
}
