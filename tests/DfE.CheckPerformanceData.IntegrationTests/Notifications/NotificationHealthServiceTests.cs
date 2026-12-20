using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

[Collection(nameof(NotificationStatsCollection))]
public sealed class NotificationHealthServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.ExecuteSqlRawAsync("""
            TRUNCATE subscriber_tokens, notification_send_recipients, notification_sends,
                page_subscriptions, list_subscriptions, mailing_lists, subscribers,
                email_template_versions, email_templates, "PageNodeVersions", "PageNodes"
            RESTART IDENTITY CASCADE
            """);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static NotificationHealthService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now,
        DfE.CheckPerformanceData.Application.Notify.INotifyRuntime? runtime = null) =>
        new(ctx, runtime ?? Fixtures.NotifyRuntimeStub.Simulating(), new SteppableTimeProvider(new DateTimeOffset(now, TimeSpan.Zero)));

    [Fact]
    public async Task SendingOff_FlagsHeld()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var runtime = NSubstitute.Substitute.For<DfE.CheckPerformanceData.Application.Notify.INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new DfE.CheckPerformanceData.Application.Notify.NotifyRuntimeState(
            Mode: DfE.CheckPerformanceData.Application.Notify.NotifyMode.SendingOff,
            KeySource: DfE.CheckPerformanceData.Application.Notify.ValueSource.None,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: DfE.CheckPerformanceData.Application.Notify.ValueSource.None,
            ReplyToId: null, ReplyToIdSource: DfE.CheckPerformanceData.Application.Notify.ValueSource.None,
            SendingEnabled: false,
            ServiceLabel: DfE.CheckPerformanceData.Application.Notify.NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [],
            DirectSends: DfE.CheckPerformanceData.Application.Notify.DirectSendBehaviour.Mock,
            Outbox: DfE.CheckPerformanceData.Application.Notify.OutboxBehaviour.Hold));

        var report = await Sut(ctx, now, runtime).GetReportAsync();

        Assert.True(report.SendingHeld);
    }

    // A pause after repeated Notify failures is written to the settings row, not the runtime
    // state, so the report reads it from there. It is reported on its own: it ends by itself, so
    // the "turned back on" wording of a hold would be wrong for it.
    [Fact]
    public async Task APersistedOutboxPause_IsReportedWithItsEnd()
    {
        var now = DateTime.UtcNow;
        var until = now.AddMinutes(20);
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, until));
        try
        {
            var report = await Sut(ctx, now).GetReportAsync();

            Assert.NotNull(report.OutboxPausedUntilUtc);
            Assert.Equal(until, report.OutboxPausedUntilUtc!.Value, TimeSpan.FromMilliseconds(1));
            Assert.False(report.SendingHeld);
        }
        finally
        {
            await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
        }
    }

    [Fact]
    public async Task APauseThatHasEnded_IsNotReported()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
            set => set.SetProperty(s => s.OutboxPausedUntilUtc, now.AddMinutes(-1)));
        try
        {
            var report = await Sut(ctx, now).GetReportAsync();

            Assert.Null(report.OutboxPausedUntilUtc);
        }
        finally
        {
            await ctx.NotifyServiceSettings.ExecuteUpdateAsync(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, (DateTime?)null));
        }
    }

    [Fact]
    public async Task Live_DoesNotFlagHeld()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var runtime = NSubstitute.Substitute.For<DfE.CheckPerformanceData.Application.Notify.INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new DfE.CheckPerformanceData.Application.Notify.NotifyRuntimeState(
            Mode: DfE.CheckPerformanceData.Application.Notify.NotifyMode.Live,
            KeySource: DfE.CheckPerformanceData.Application.Notify.ValueSource.Configuration,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: DfE.CheckPerformanceData.Application.Notify.ValueSource.None,
            ReplyToId: null, ReplyToIdSource: DfE.CheckPerformanceData.Application.Notify.ValueSource.None,
            SendingEnabled: true,
            ServiceLabel: "Test service",
            ConfiguredValueWarnings: [],
            DirectSends: DfE.CheckPerformanceData.Application.Notify.DirectSendBehaviour.Send,
            Outbox: DfE.CheckPerformanceData.Application.Notify.OutboxBehaviour.Send));

        var report = await Sut(ctx, now, runtime).GetReportAsync();

        Assert.False(report.SendingHeld);
    }

    [Fact]
    public async Task AWidgetPointingAtAMissingList_IsReportedWithItsPage()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await SubscribeWidgetPageAsync(ctx, "missing-list-key", now);

        var report = await Sut(ctx, now).GetReportAsync();

        var widget = Assert.Single(report.Widgets);
        Assert.Equal("missing-list-key", widget.ListKey);
        Assert.Equal(MisconfiguredWidgetReason.NoSuchList, widget.Reason);
    }

    [Fact]
    public async Task AWidgetWithNoListKey_IsReported()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await SubscribeWidgetPageAsync(ctx, listKey: null, now);

        var report = await Sut(ctx, now).GetReportAsync();

        var widget = Assert.Single(report.Widgets);
        Assert.Equal(MisconfiguredWidgetReason.NoListKey, widget.Reason);
    }

    [Fact]
    public async Task AWidgetOnAClosedList_IsReportedAsClosed()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = Guid.NewGuid(), Key = "closed-list", Name = "Closed", IsActive = false, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();
        await SubscribeWidgetPageAsync(ctx, "closed-list", now);

        var report = await Sut(ctx, now).GetReportAsync();

        var widget = Assert.Single(report.Widgets);
        Assert.Equal(MisconfiguredWidgetReason.ListClosed, widget.Reason);
    }

    [Fact]
    public async Task AWidgetOnAnOpenList_IsNotReported()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = Guid.NewGuid(), Key = "open-list", Name = "Open", IsActive = true, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();
        await SubscribeWidgetPageAsync(ctx, "open-list", now);

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task APageModeWidget_IsIgnored()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await WidgetPageAsync(ctx, mode: "page", listKey: "irrelevant", isCurrent: true, now);

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task ADraftOnlyWidget_IsIgnored()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await WidgetPageAsync(ctx, mode: "list", listKey: "missing", isCurrent: false, now);

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task ADeletedPagesWidget_IsIgnored()
    {
        // The page carries a genuinely misconfigured widget, but the page itself is gone — there is
        // nobody left for an editor to fix it for, so it must not appear on the "needs attention"
        // list.
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var pageId = await SubscribeWidgetPageAsync(ctx, "missing-list-key", now);
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == pageId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.DeletedDate, now));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task AKeyDifferingOnlyInCase_Matches()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = Guid.NewGuid(), Key = "case-list", Name = "Case", IsActive = true, CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();
        await SubscribeWidgetPageAsync(ctx, "CASE-LIST", now);

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task MalformedContent_IsSkipped_NotThrown()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var pageId = Guid.NewGuid();
        var slug = pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"health-{slug}", Title = "Malformed",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        ctx.PageNodeVersions.Add(new PageNodeVersion
        {
            Id = Guid.NewGuid(), PageNodeId = pageId, VersionId = 1, IsCurrent = true,
            Content = "{ not valid json subscribe", BodyPlainText = string.Empty,
            CreatedDate = now, UpdatedDate = now
        });
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.Widgets);
    }

    [Fact]
    public async Task TemplatesWithADraftAboveThePublishedVersion_AreListed()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        // v1 published, v2 draft: listed.
        await TemplateWithVersionsAsync(ctx, "with-draft", now, (1, true), (2, false));
        // v1 published only: not listed.
        await TemplateWithVersionsAsync(ctx, "published-only", now, (1, true));
        // v1 draft only, nothing published: listed with a null published version.
        await TemplateWithVersionsAsync(ctx, "draft-only", now, (1, false));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Contains(report.TemplateDrafts, t => t.Key == "with-draft" && t.LiveVersion == 1 && t.DraftVersion == 2);
        Assert.DoesNotContain(report.TemplateDrafts, t => t.Key == "published-only");
        Assert.Contains(report.TemplateDrafts, t => t.Key == "draft-only" && t.LiveVersion == null);
    }

    [Fact]
    public async Task TemplateDraftsRow_ResolvesTheLiveVersion_AgainstTheInjectedClock_NotTheWallClock()
    {
        // A start years ahead of the real wall clock but at (just before) the injected "now": only
        // reading the injected clock can call this version live.
        var now = DateTime.UtcNow.AddYears(5);
        await using var ctx = fixture.CreateContext();
        await TemplateWithVersionsAsync(ctx, "future-live", now, (1, true), (2, false));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Contains(report.TemplateDrafts, t => t.Key == "future-live" && t.LiveVersion == 1 && t.DraftVersion == 2);
    }

    [Fact]
    public async Task SharedAddresses_AreCountedAndMasked()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var email = "alice@x.test";
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
            Origin = "SignedIn", CreatedAtUtc = now
        });
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
            Origin = "SignedIn", CreatedAtUtc = now
        });
        // Anonymous row with the same address is not a pair (no UserSub).
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = null, EmailNormalised = email,
            Origin = "Anonymous", CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal(1, report.SharedAddressCount);
        Assert.Contains(RecipientMask.Mask(email), report.SharedAddressesMasked);
    }

    // The count is every shared address. The page shows ten, picked in the database in a fixed
    // order, so the addresses are not all read into memory and the same ten show each time.
    [Fact]
    public async Task SharedAddresses_CountEveryAddress_ButMaskOnlyTheFirstTenInOrder()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var emails = Enumerable.Range(0, 12).Select(i => $"shared-{i:D2}@x.test").ToList();
        foreach (var email in emails.AsEnumerable().Reverse())
        {
            for (var pair = 0; pair < 2; pair++)
            {
                ctx.Subscribers.Add(new Subscriber
                {
                    Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = email,
                    Origin = "SignedIn", CreatedAtUtc = now
                });
            }
        }
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal(12, report.SharedAddressCount);
        Assert.Equal(emails.Take(10).Select(RecipientMask.Mask), report.SharedAddressesMasked);
    }

    [Fact]
    public async Task UnconfirmedSignups_WithNoneLive_AreZeroWithNoOldest()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal(0, report.UnconfirmedSignups);
        Assert.Null(report.OldestUnconfirmedSignupUtc);
    }

    [Fact]
    public async Task StuckSends_AreListedOldestFirst()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx, now);

        var middle = await SendWithRecipientAsync(ctx, page, now.AddHours(-3), "Pending", null, null);
        var newest = await SendWithRecipientAsync(ctx, page, now.AddHours(-2), "Pending", null, null);
        var oldest = await SendWithRecipientAsync(ctx, page, now.AddHours(-5), "Sending", null, null);

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal([oldest, middle, newest], report.StuckSends.Select(s => s.SendId));
    }

    [Fact]
    public async Task UnconfirmedSignups_CountLiveTokensAndReportTheOldest()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var subscriberId = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = null, EmailNormalised = $"unconf-{Guid.NewGuid():N}@school.test",
            Origin = "Anonymous", CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();

        var scope = SubscriberTokenScope.ConfirmAddress.ToString();
        Token(ctx, subscriberId, scope, now.AddDays(-3)); // live, oldest
        Token(ctx, subscriberId, scope, now.AddDays(-1)); // live
        Token(ctx, subscriberId, scope, now.AddDays(-2), usedAtUtc: now); // used
        Token(ctx, subscriberId, scope, now.AddDays(-2), expiresAtUtc: now.AddDays(-1)); // expired
        Token(ctx, subscriberId, scope, now.AddDays(-2), revokedAtUtc: now); // revoked
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal(2, report.UnconfirmedSignups);
        Assert.NotNull(report.OldestUnconfirmedSignupUtc);
        Assert.True(Math.Abs((report.OldestUnconfirmedSignupUtc!.Value - now.AddDays(-3)).TotalSeconds) < 5);
    }

    [Fact]
    public async Task StuckSends_AreOlderThanAnHourWithWorkOutstanding()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var page = await PageAsync(ctx, now);

        var stuckId = await SendWithRecipientAsync(ctx, page, now.AddHours(-2), "Pending", null, null); // in
        await SendWithRecipientAsync(ctx, page, now.AddHours(-2), "Sent", now, DateTime.UtcNow); // complete, out
        await SendWithRecipientAsync(ctx, page, now.AddMinutes(-30), "Pending", null, null); // too recent, out

        var cancelledSendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = cancelledSendId, Kind = "PageChanged", PageNodeId = page, Subject = "cancelled",
            CreatedAtUtc = now.AddHours(-2), CancelledAtUtc = now, RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = cancelledSendId, SubscriberId = await SubscriberAsync(ctx, now),
            Status = "Pending", CreatedAtUtc = now.AddHours(-2)
        });
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        var stuckIds = report.StuckSends.Select(s => s.SendId).ToList();
        Assert.Contains(stuckId, stuckIds);
        Assert.Single(report.StuckSends);
    }

    [Fact]
    public async Task Suppressed_IsCounted()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}",
            EmailNormalised = $"suppressed-{Guid.NewGuid():N}@school.test",
            Origin = "SignedIn", CreatedAtUtc = now, SuppressedAtUtc = now,
            SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Equal(1, report.Suppressed);
    }

    // IsCurrent is a cache written when a page is saved, and nothing updates it as time passes. The
    // version that is live is the one whose window holds now.
    [Fact]
    public async Task AWidgetOnAVersionThatWentLiveSinceItWasSaved_IsReported()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var pageId = await WidgetPageAsync(ctx, "list", "scheduled-missing", isCurrent: false, now);
        await ctx.PageNodeVersions.Where(v => v.PageNodeId == pageId)
            .ExecuteUpdateAsync(set => set.SetProperty(v => v.PublishFrom, now.AddHours(-1)));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Contains(report.Widgets, w => w.PageNodeId == pageId);
    }

    [Fact]
    public async Task AWidgetOnAVersionWhoseWindowHasClosed_IsNotReported_WhateverIsCurrentSays()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var pageId = await WidgetPageAsync(ctx, "list", "expired-missing", isCurrent: true, now);
        await ctx.PageNodeVersions.Where(v => v.PageNodeId == pageId)
            .ExecuteUpdateAsync(set => set.SetProperty(v => v.PublishTo, now.AddHours(-1)));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.DoesNotContain(report.Widgets, w => w.PageNodeId == pageId);
    }

    // ── Seeding helpers ─────────────────────────────────────────────────────

    private static Task<Guid> SubscribeWidgetPageAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string? listKey, DateTime now) =>
        WidgetPageAsync(ctx, "list", listKey, isCurrent: true, now);

    private static async Task<Guid> WidgetPageAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        string mode, string? listKey, bool isCurrent, DateTime now)
    {
        var pageId = Guid.NewGuid();
        var slug = pageId.ToString("N")[..12];
        var props = new JsonObject { ["mode"] = mode };
        if (listKey is not null) props["listKey"] = listKey;

        var tree = new List<ContentNode> { new WidgetNode { Type = "subscribe", Props = props } };

        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"health-{slug}", Title = "Health test page",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        ctx.PageNodeVersions.Add(new PageNodeVersion
        {
            Id = Guid.NewGuid(), PageNodeId = pageId, VersionId = 1, IsCurrent = isCurrent,
            PublishFrom = isCurrent ? now.AddDays(-1) : null,
            Content = ContentPageJson.Serialize(tree), BodyPlainText = string.Empty,
            CreatedDate = now, UpdatedDate = now
        });
        await ctx.SaveChangesAsync();
        return pageId;
    }

    private static async Task TemplateWithVersionsAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        string key, DateTime now, params (int VersionId, bool Published)[] versions)
    {
        var templateId = Guid.NewGuid();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = templateId, Key = key, Name = key, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        foreach (var (versionId, published) in versions)
        {
            ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(), EmailTemplateId = templateId, VersionId = versionId,
                PublishFromUtc = published ? now.AddMinutes(-1) : null, Subject = "s", Body = "b", CreatedAtUtc = now,
                PublishedAtUtc = published ? now : null
            });
        }
        await ctx.SaveChangesAsync();
    }

    private static void Token(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, Guid subscriberId, string scope,
        DateTime createdAt, DateTime? usedAtUtc = null, DateTime? revokedAtUtc = null, DateTime? expiresAtUtc = null)
    {
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, TokenHash = Guid.NewGuid().ToString("N"),
            Scope = scope, CreatedAtUtc = createdAt, UsedAtUtc = usedAtUtc, RevokedAtUtc = revokedAtUtc,
            ExpiresAtUtc = expiresAtUtc ?? createdAt.AddDays(7)
        });
    }

    private static async Task<Guid> PageAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now)
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"health-{slug}", Title = "Health send page",
            PageType = "content", CreatedDate = now, UpdatedDate = now
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SubscriberAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now)
    {
        var id = Guid.NewGuid();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = $"health-{id:N}@school.test",
            Origin = "SignedIn", CreatedAtUtc = now
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static async Task<Guid> SendWithRecipientAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, Guid pageId, DateTime createdAt,
        string status, DateTime? completedAt, DateTime? sentAt)
    {
        var sendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "s",
            CreatedAtUtc = createdAt, RecipientCount = 1, CompletedAtUtc = completedAt
        });
        var subscriberId = await SubscriberAsync(ctx, createdAt);
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
            Status = status, CreatedAtUtc = createdAt, SentAtUtc = sentAt
        });
        await ctx.SaveChangesAsync();
        return sendId;
    }

    // ── Template gaps ─────────────────────────────────────────────────────────

    private static async Task<Guid> TemplateAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now,
        params (int VersionId, DateTime? From, DateTime? To)[] versions)
    {
        var templateId = Guid.NewGuid();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = templateId, Key = $"gap-{templateId:N}", Name = "Gap test",
            CreatedAtUtc = now, UpdatedAtUtc = now
        });
        foreach (var (versionId, from, to) in versions)
        {
            ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(), EmailTemplateId = templateId, VersionId = versionId,
                PublishFromUtc = from, PublishToUtc = to, Subject = "s", Body = "b", CreatedAtUtc = now
            });
        }
        await ctx.SaveChangesAsync();
        return templateId;
    }

    private static async Task<Guid> TemplateAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, DateTime now, string key,
        params (int VersionId, DateTime? From, DateTime? To)[] versions)
    {
        var templateId = Guid.NewGuid();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = templateId, Key = key, Name = "Gap test", CreatedAtUtc = now, UpdatedAtUtc = now
        });
        foreach (var (versionId, from, to) in versions)
        {
            ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(), EmailTemplateId = templateId, VersionId = versionId,
                PublishFromUtc = from, PublishToUtc = to, Subject = "s", Body = "b", CreatedAtUtc = now
            });
        }
        await ctx.SaveChangesAsync();
        return templateId;
    }

    [Fact]
    public async Task ARequiredTemplateWithNothingLive_IsAGap()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        // The system-template key itself makes it "required" — no enabled rule is needed.
        await TemplateAsync(ctx, now, IPagePublishNotifier.PageChangedTemplateKey, (1, null, null));

        var report = await Sut(ctx, now).GetReportAsync();

        var gap = Assert.Single(report.TemplateGaps, g => g.Key == IPagePublishNotifier.PageChangedTemplateKey);
        Assert.True(gap.IsRequired);
        Assert.Null(gap.LiveVersion);
    }

    [Fact]
    public async Task ATemplateWhoseLiveVersionEndsWithinAWeekWithNothingToFollow_IsAGap()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        var templateId = await TemplateAsync(ctx, now, (1, now.AddDays(-30), now.AddDays(3)));

        var report = await Sut(ctx, now).GetReportAsync();

        var gap = Assert.Single(report.TemplateGaps, g => g.LiveVersion != null);
        Assert.Equal(1, gap.LiveVersion);
        Assert.False(gap.IsRequired);
    }

    [Fact]
    public async Task ATemplateWhoseLiveVersionEndsButAnEarlierOneReturns_IsNotAGap()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        // v1 open-ended from a month ago; v2 a temporary replacement ending in 3 days — when it
        // ends, v1 is still open and takes back over, so this is not a gap.
        await TemplateAsync(
            ctx, now, (1, now.AddDays(-30), null), (2, now.AddDays(-1), now.AddDays(3)));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.TemplateGaps);
    }

    [Fact]
    public async Task ATemplateWhoseLiveVersionEndsInAMonth_IsNotAGap()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await TemplateAsync(ctx, now, (1, now.AddDays(-1), now.AddDays(30)));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.TemplateGaps);
    }

    [Fact]
    public async Task ATemplateWithAScheduledVersionAndNoDraft_IsNotReportedAsHavingUnpublishedChanges()
    {
        var now = DateTime.UtcNow;
        await using var ctx = fixture.CreateContext();
        await TemplateAsync(ctx, now, (1, now.AddDays(-1), null), (2, now.AddDays(3), null));

        var report = await Sut(ctx, now).GetReportAsync();

        Assert.Empty(report.TemplateDrafts);
    }
}
