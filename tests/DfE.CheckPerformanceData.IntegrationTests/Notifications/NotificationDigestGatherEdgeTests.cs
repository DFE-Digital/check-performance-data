using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The gather when the schedule changes, when nothing is waiting, and in summer time. A period is
/// done when a run exists for it or for any later period, so moving the weekday or the hour never
/// sends an extra summary. Every test uses dates in 2033 (or 2025, before any template version is
/// live), and the clean-up removes them, so a later run never hides an earlier test's period.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDigestGatherEdgeTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _createdTemplateIds = [];
    private readonly List<Guid> _summarySendIds = [];

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 5) =>
        new(2033, month, day, hour, minute, 0, TimeSpan.Zero);

    private static bool OwnYear(DateOnly date) => date.Year is 2033 or 2025;

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var seed = new EmailTemplateService(ctx, null, new FakeClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var before = await ctx.EmailTemplates.Select(t => t.Id).ToListAsync();
        await seed.EnsureSystemTemplatesAsync();
        _createdTemplateIds.AddRange(
            (await ctx.EmailTemplates.Select(t => t.Id).ToListAsync()).Except(before));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var runs = await ctx.NotificationDigestRuns
            .Where(r => r.PeriodDate.Year == 2033 || r.PeriodDate.Year == 2025).ToListAsync();
        var digestSendIds = runs.Where(r => r.NotificationSendId != null).Select(r => r.NotificationSendId!.Value).ToList();
        var pageSendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        var sendIds = digestSendIds.Concat(pageSendIds).Concat(_summarySendIds).ToList();
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2033 || r.PeriodDate.Year == 2025).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateEvents.Where(e => _createdTemplateIds.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _createdTemplateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _createdTemplateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> PageAsync()
    {
        var id = Guid.NewGuid();
        var slug = id.ToString("N")[..12];
        _pageIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"digest-edge-{slug}", Title = "Digest edge page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SubscriberAsync(string cadence, string? email = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email ?? $"{id:N}@school.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            DigestCadence = cadence
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task FollowAsync(Guid subscriberId, Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>A follower with the given cadence, and one change of the page they follow held for them.</summary>
    private async Task<Guid> HeldChangeAsync(string cadence)
    {
        var person = await SubscriberAsync(cadence);
        var page = await PageAsync();
        await FollowAsync(person, page);
        return await ChangeAsync(page);
    }

    private async Task<Guid> ChangeAsync(Guid pageId)
    {
        await using var ctx = fixture.CreateContext();
        return (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
            pageId, "Page updated", null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
    }

    private static ISettingService Settings(int hour = 8, int weekday = 1)
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(hour);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(weekday);
        return settings;
    }

    private async Task<DigestGatherResult> GatherAsync(
        string cadence, DateTimeOffset now, int hour = 8, int weekday = 1)
    {
        await using var ctx = fixture.CreateContext();
        return await new NotificationDigestGatherer(ctx, Settings(hour, weekday), new FakeClock(now))
            .RunCadenceAsync(cadence);
    }

    private async Task<List<DateOnly>> RunDatesAsync(string cadence)
    {
        await using var ctx = fixture.CreateContext();
        return (await ctx.NotificationDigestRuns.Where(r => r.Cadence == cadence).Select(r => r.PeriodDate).ToListAsync())
            .Where(OwnYear).Order().ToList();
    }

    private async Task<Guid?> GatheredIntoAsync(Guid pageSendId)
    {
        await using var ctx = fixture.CreateContext();
        return (await ctx.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == pageSendId)).DigestRecipientId;
    }

    // A summary is grouped by address. Its row keeps the address it was grouped under, so a
    // sign-in that later moves the subscriber to a new address does not send the old mailbox's
    // summary there.
    [Fact]
    public async Task Gather_StoresTheAddressTheSummaryWasGroupedUnder()
    {
        var email = $"digest-{Guid.NewGuid():N}@school.test";
        var person = await SubscriberAsync(DigestCadence.Daily, email);
        var page = await PageAsync();
        await FollowAsync(person, page);
        var change = await ChangeAsync(page);

        Assert.Equal(DigestGatherStatus.Queued, (await GatherAsync(DigestCadence.Daily, Utc(3, 7, 8))).Status);

        var rowId = await GatheredIntoAsync(change);
        await using var verify = fixture.CreateContext();
        Assert.Equal(email, (await verify.NotificationSendRecipients.SingleAsync(r => r.Id == rowId)).SentToEmail);
    }

    // A gather read the live summary version before an admin ended it. The version is locked
    // inside the gather's transaction, so the change is waited for and seen, and no summary names a
    // version that was no longer live when the summary was saved.
    [Fact]
    public async Task Gather_RacingTheEndOfTheLiveSummaryVersion_QueuesNoSummaryForIt()
    {
        await HeldChangeAsync(DigestCadence.Daily);
        Guid templateId;
        List<(Guid Id, DateTime? To)> before;
        await using (var read = fixture.CreateContext())
        {
            templateId = await read.EmailTemplates
                .Where(t => t.Key == EmailTemplateCatalogue.DigestDailyKey).Select(t => t.Id).SingleAsync();
            before = (await read.EmailTemplateVersions.Where(v => v.EmailTemplateId == templateId)
                .Select(v => new { v.Id, v.PublishToUtc }).ToListAsync())
                .Select(v => (v.Id, v.PublishToUtc)).ToList();
        }

        try
        {
            DigestGatherResult result;
            await using (var end = await UncommittedChange.EndTemplateVersionsAsync(
                fixture.ConnectionString, templateId, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc)))
            {
                result = await end.CommitWhileRunningAsync(() => GatherAsync(DigestCadence.Daily, Utc(3, 7, 8)));
            }

            Assert.NotEqual(DigestGatherStatus.Queued, result.Status);
            await using var verify = fixture.CreateContext();
            var versionIds = before.Select(v => v.Id).ToList();
            Assert.False(await verify.NotificationSends.AnyAsync(s =>
                s.CreatedAtUtc.Year == 2033
                && s.EmailTemplateVersionId != null && versionIds.Contains(s.EmailTemplateVersionId.Value)));
        }
        finally
        {
            await using var restore = fixture.CreateContext();
            foreach (var (id, to) in before)
            {
                await restore.EmailTemplateVersions.Where(v => v.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(v => v.PublishToUtc, to));
            }
        }
    }

    [Fact]
    public async Task WeekdayMovedLater_DoesNotSendAnExtraSummary_AndSendsOnTheNewDay()
    {
        // Weekly on Monday: the summary for Monday 7 March went out.
        await HeldChangeAsync(DigestCadence.Weekly);
        Assert.Equal(DigestGatherStatus.Queued, (await GatherAsync(DigestCadence.Weekly, Utc(3, 7, 8))).Status);
        var waiting = await HeldChangeAsync(DigestCadence.Weekly);

        // On Tuesday the day moves to Friday. The most recent Friday (4 March) is before Monday's run.
        var tuesday = await GatherAsync(DigestCadence.Weekly, Utc(3, 8, 9), weekday: 5);
        var friday = await GatherAsync(DigestCadence.Weekly, Utc(3, 11, 8), weekday: 5);

        Assert.Equal(DigestGatherStatus.AlreadyDone, tuesday.Status);
        Assert.Equal(DigestGatherStatus.Queued, friday.Status);
        Assert.Equal([new DateOnly(2033, 3, 7), new DateOnly(2033, 3, 11)], await RunDatesAsync(DigestCadence.Weekly));
        Assert.NotNull(await GatheredIntoAsync(waiting));
    }

    [Fact]
    public async Task HourMovedLater_OnTheFirstDay_DoesNotSendASecondSummary()
    {
        // The first day of daily summaries: one went out at 08:00 on 7 March, and no earlier run exists.
        await HeldChangeAsync(DigestCadence.Daily);
        Assert.Equal(DigestGatherStatus.Queued, (await GatherAsync(DigestCadence.Daily, Utc(3, 7, 8))).Status);
        var waiting = await HeldChangeAsync(DigestCadence.Daily);

        // At 08:30 the hour moves to 09:00. The most recent 09:00 is on 6 March, before the run.
        var afterChange = await GatherAsync(DigestCadence.Daily, Utc(3, 7, 8, 30), hour: 9);
        var nextDay = await GatherAsync(DigestCadence.Daily, Utc(3, 8, 9), hour: 9);

        Assert.Equal(DigestGatherStatus.AlreadyDone, afterChange.Status);
        Assert.Equal(DigestGatherStatus.Queued, nextDay.Status);
        Assert.Equal([new DateOnly(2033, 3, 7), new DateOnly(2033, 3, 8)], await RunDatesAsync(DigestCadence.Daily));
        Assert.NotNull(await GatheredIntoAsync(waiting));
    }

    [Fact]
    public async Task NothingWaiting_AndNoTemplateLive_RecordsTheRun_AsNoItems()
    {
        // 2025 is before the seeded template versions were published, so none is live. Nothing is
        // waiting, so there is nothing to hold: the period is recorded and nothing is reported.
        var result = await GatherAsync(DigestCadence.Daily, new DateTimeOffset(2025, 3, 11, 8, 5, 0, TimeSpan.Zero));

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        Assert.Equal([new DateOnly(2025, 3, 11)], await RunDatesAsync(DigestCadence.Daily));
    }

    [Fact]
    public async Task TemplateNotLive_WithChangesWaiting_HoldsThem_AndASecondPassTriesAgain()
    {
        var waiting = await HeldChangeAsync(DigestCadence.Daily);
        var at = new DateTimeOffset(2025, 3, 11, 8, 5, 0, TimeSpan.Zero);

        var first = await GatherAsync(DigestCadence.Daily, at);
        var second = await GatherAsync(DigestCadence.Daily, at.AddMinutes(5));

        Assert.Equal(DigestGatherStatus.TemplateNotLive, first.Status);
        Assert.Equal(DigestGatherStatus.TemplateNotLive, second.Status);
        Assert.Empty(await RunDatesAsync(DigestCadence.Daily));
        Assert.Null(await GatheredIntoAsync(waiting));
    }

    [Fact]
    public async Task WeeklyOnWednesdayEvening_InSummerTime_DueAtTheLondonHour()
    {
        // The summary for Wednesday 1 June went out. 18:00 London on 8 June 2033 is 17:00 UTC.
        Assert.Equal(DigestGatherStatus.NoItems,
            (await GatherAsync(DigestCadence.Weekly, Utc(6, 2, 9), hour: 18, weekday: 3)).Status);
        var waiting = await HeldChangeAsync(DigestCadence.Weekly);

        var justBefore = await GatherAsync(DigestCadence.Weekly, Utc(6, 8, 16, 59), hour: 18, weekday: 3);
        var justAfter = await GatherAsync(DigestCadence.Weekly, Utc(6, 8, 17, 1), hour: 18, weekday: 3);
        var thursday = await GatherAsync(DigestCadence.Weekly, Utc(6, 9, 17, 1), hour: 18, weekday: 3);

        Assert.Equal(DigestGatherStatus.AlreadyDone, justBefore.Status);
        Assert.Equal(DigestGatherStatus.Queued, justAfter.Status);
        Assert.Equal(DigestGatherStatus.AlreadyDone, thursday.Status);
        Assert.Equal([new DateOnly(2033, 6, 1), new DateOnly(2033, 6, 8)], await RunDatesAsync(DigestCadence.Weekly));
        Assert.NotNull(await GatheredIntoAsync(waiting));
    }

    private async Task<DigestGatherResult> GatherErasingAsync(DateTimeOffset now, params Guid[] erase)
    {
        await using var ctx = fixture.CreateContext();
        var gatherer = new NotificationDigestGatherer(ctx, Settings(), new FakeClock(now))
        {
            // An erasure that commits after the gather read the items, before it wrote the summary.
            BeforeSubscriberLock = async () =>
            {
                await using var other = fixture.CreateContext();
                await other.Subscribers.Where(s => erase.Contains(s.Id)).ExecuteDeleteAsync();
            }
        };
        return await gatherer.RunCadenceAsync(DigestCadence.Daily);
    }

    [Fact]
    public async Task SubscriberErasedDuringTheGather_IsLeftOut_AndTheOthersGetTheirSummary()
    {
        var erased = await SubscriberAsync(DigestCadence.Daily);
        var stays = await SubscriberAsync(DigestCadence.Daily);
        var page = await PageAsync();
        await FollowAsync(erased, page); await FollowAsync(stays, page);
        await ChangeAsync(page);

        var result = await GatherErasingAsync(Utc(3, 15, 8), erased);

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        Assert.Equal(1, result.Recipients);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == result.SendId);
        Assert.Equal(stays, row.SubscriberId);
    }

    [Fact]
    public async Task SharedMailbox_KeptRowErasedDuringTheGather_TheOtherRowGetsTheSummary()
    {
        // The signed-in row is the one that de-duplication keeps; the erasure removes it.
        var kept = await SubscriberAsync(DigestCadence.Daily, "erase-shared@school.test");
        var other = Guid.NewGuid();
        _subscriberIds.Add(other);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = other, UserSub = null, EmailNormalised = "erase-shared@school.test",
                Origin = "Anonymous", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                DigestCadence = DigestCadence.Daily
            });
            await ctx.SaveChangesAsync();
        }
        var page1 = await PageAsync();
        var page2 = await PageAsync();
        await FollowAsync(kept, page1); await FollowAsync(other, page2);
        await ChangeAsync(page1);
        var survivorChange = await ChangeAsync(page2);

        var result = await GatherErasingAsync(Utc(3, 16, 8), kept);

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == result.SendId);
        Assert.Equal(other, row.SubscriberId);
        Assert.Equal(row.Id, await GatheredIntoAsync(survivorChange));
    }

    [Fact]
    public async Task EveryHeldSubscriberErasedDuringTheGather_RecordsTheRun_WithNoSend()
    {
        var erased = await SubscriberAsync(DigestCadence.Daily);
        var page = await PageAsync();
        await FollowAsync(erased, page);
        await ChangeAsync(page);

        var result = await GatherErasingAsync(Utc(3, 17, 8), erased);

        Assert.Equal(DigestGatherStatus.NoItems, result.Status);
        Assert.Equal([new DateOnly(2033, 3, 17)], await RunDatesAsync(DigestCadence.Daily));
    }

    private sealed class CompletionCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public int Completions;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE notification_sends", StringComparison.Ordinal)
                && command.CommandText.Contains("completed_at_utc", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref Completions);
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task RunAsync_CompletesFinishedSendsOncePerPass()
    {
        var counter = new CompletionCounter();
        await using var ctx = fixture.CreateRetryingContext(counter);

        await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(Utc(3, 21, 8))).RunAsync();

        Assert.Equal(1, counter.Completions);
    }

    [Fact]
    public async Task RunAsync_ADailyFailure_StillGathersWeekly_AndCompletesTheSend()
    {
        var weeklyChange = await HeldChangeAsync(DigestCadence.Weekly);
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour)
            .Returns(_ => throw new InvalidOperationException("settings unavailable"), _ => 8);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(1);
        await using var ctx = fixture.CreateContext();

        // Monday 14 March 2033, after 08:00 London: both cadences are due.
        var results = await new NotificationDigestGatherer(ctx, settings, new FakeClock(Utc(3, 14, 8))).RunAsync();

        Assert.Equal([DigestCadence.Daily, DigestCadence.Weekly], results.Select(r => r.Cadence).ToArray());
        Assert.Equal(DigestGatherStatus.Failed, results[0].Status);
        Assert.IsType<InvalidOperationException>(results[0].Error);
        Assert.Equal(DigestGatherStatus.Queued, results[1].Status);
        Assert.Empty(await RunDatesAsync(DigestCadence.Daily));
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == weeklyChange)).CompletedAtUtc);
    }

    [Fact]
    public async Task OpenSends_HaveAPartialIndex()
    {
        await using var ctx = fixture.CreateContext();
        var definition = await ctx.Database
            .SqlQuery<string>($"""
                SELECT indexdef AS "Value" FROM pg_indexes
                WHERE tablename = 'notification_sends' AND indexname = 'ix_notification_sends_open'
                """)
            .SingleOrDefaultAsync();

        Assert.NotNull(definition);
        Assert.Contains("completed_at_utc IS NULL", definition);
        Assert.Contains("cancelled_at_utc IS NULL", definition);
    }

    [Theory]
    [InlineData(DigestCadence.Daily)]
    [InlineData(DigestCadence.Weekly)]
    public async Task SummarySend_StoresTheSubjectOfTheTemplateVersionItUses(string cadence)
    {
        await HeldChangeAsync(cadence);

        var result = await GatherAsync(cadence, Utc(3, 28, 8));

        Assert.Equal(DigestGatherStatus.Queued, result.Status);
        await using var verify = fixture.CreateContext();
        var send = await verify.NotificationSends.SingleAsync(s => s.Id == result.SendId);
        var version = await verify.EmailTemplateVersions.SingleAsync(v => v.Id == send.EmailTemplateVersionId);
        Assert.Equal(version.Subject, send.Subject);
    }

    private async Task SwitchCadenceAsync(Guid subscriberId, string cadence)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => s.Id == subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DigestCadence, cadence));
    }

    [Theory]
    [InlineData(DigestCadence.Daily, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Weekly, DigestCadence.Daily)]
    public async Task CadenceSwitchedWhileAChangeIsHeld_TheChangeGoesInTheNewCadencesSummary(string from, string to)
    {
        var person = await SubscriberAsync(from);
        var page = await PageAsync();
        await FollowAsync(person, page);
        var change = await ChangeAsync(page);
        await SwitchCadenceAsync(person, to);

        // Monday 4 April 2033, after 08:00 London: both cadences are due. The old cadence goes first.
        var old = await GatherAsync(from, Utc(4, 4, 8));
        var stillHeld = await GatheredIntoAsync(change);
        var current = await GatherAsync(to, Utc(4, 4, 8));

        Assert.Equal(DigestGatherStatus.NoItems, old.Status);
        Assert.Null(stillHeld);
        Assert.Equal(DigestGatherStatus.Queued, current.Status);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == current.SendId);
        Assert.Equal(person, row.SubscriberId);
        Assert.Equal(row.Id, await GatheredIntoAsync(change));
    }

    // The repair steps in docs/technical/local-development/notify-configuration.md, run as written.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GatherAgainByHand_ReleasesOnlyTheUnsentChanges_OfAStoppedSummary(bool sendNow)
    {
        var sentChange = await HeldChangeAsync(DigestCadence.Daily);
        var stoppedChange = await HeldChangeAsync(DigestCadence.Daily);
        var summary = await GatherAsync(DigestCadence.Daily, Utc(4, 18, 8));
        var summaryId = summary.SendId!.Value;
        _summarySendIds.Add(summaryId);
        await using (var ctx = fixture.CreateContext())
        {
            // One email went before an admin stopped the summary.
            var sentRow = (await ctx.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == sentChange)).DigestRecipientId;
            await ctx.NotificationSendRecipients.Where(r => r.Id == sentRow)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Status, "Sent"));
            Assert.Equal(SendStopResult.Stopped, (await new NotificationOutbox(ctx).CancelAsync(summaryId, "admin")).Result);
        }
        Assert.Equal(DigestGatherStatus.NoItems, (await GatherAsync(DigestCadence.Daily, Utc(4, 19, 8))).Status);

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE notification_digest_items
                SET digest_recipient_id = NULL
                WHERE digest_recipient_id IN (
                    SELECT id FROM notification_send_recipients
                    WHERE notification_send_id = {summaryId}
                      AND status = 'Skipped' AND skip_reason = 'SendCancelled');
                """);
            if (sendNow)
            {
                await ctx.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM notification_digest_runs
                    WHERE cadence = {DigestCadence.Daily}
                      AND period_date = (SELECT max(period_date) FROM notification_digest_runs
                                         WHERE cadence = {DigestCadence.Daily});
                    """);
            }
        }

        var sameDay = await GatherAsync(DigestCadence.Daily, Utc(4, 19, 8, 10));
        var nextDay = await GatherAsync(DigestCadence.Daily, Utc(4, 20, 8));

        // Released changes wait for the next due time. Deleting the latest run sends them at once.
        var again = sendNow ? sameDay : nextDay;
        Assert.Equal(DigestGatherStatus.Queued, again.Status);
        Assert.Equal(sendNow ? DigestGatherStatus.NoItems : DigestGatherStatus.AlreadyDone,
            (sendNow ? nextDay : sameDay).Status);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == again.SendId);
        Assert.Equal(row.Id, await GatheredIntoAsync(stoppedChange));
        // The change that was already emailed stays with the stopped summary.
        Assert.NotEqual(row.Id, await GatheredIntoAsync(sentChange));
        Assert.NotNull(await GatheredIntoAsync(sentChange));
    }

    [Fact]
    public async Task FinishSendsAfterRollback_FinishesASendThatWaitedOnlyForHeldChanges()
    {
        var held = await HeldChangeAsync(DigestCadence.Daily);
        await using var ctx = fixture.CreateContext();
        // The rollback drops the items table; deleting the items has the same effect on the send.
        await ctx.NotificationDigestItems.Where(i => i.NotificationSendId == held).ExecuteDeleteAsync();

        await ctx.Database.ExecuteSqlRawAsync("""
            UPDATE notification_sends s
            SET completed_at_utc = now()
            WHERE s.completed_at_utc IS NULL
              AND s.cancelled_at_utc IS NULL
              AND EXISTS (SELECT 1 FROM notification_send_recipients r
                          WHERE r.notification_send_id = s.id AND r.skip_reason = 'HeldForDigest')
              AND NOT EXISTS (SELECT 1 FROM notification_send_recipients r
                              WHERE r.notification_send_id = s.id AND r.status IN ('Pending', 'Sending'));
            """);

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == held)).CompletedAtUtc);
    }

    [Fact]
    public async Task TemplateLiveAgain_TheHeldChangesGoOutOnce()
    {
        var waiting = await HeldChangeAsync(DigestCadence.Daily);
        // 2025 is before any version is live; by 2033 the seeded version is live.
        var notLive = await GatherAsync(DigestCadence.Daily, new DateTimeOffset(2025, 3, 11, 8, 5, 0, TimeSpan.Zero));

        var live = await GatherAsync(DigestCadence.Daily, Utc(4, 25, 8));
        var nextPass = await GatherAsync(DigestCadence.Daily, Utc(4, 25, 8, 10));

        Assert.Equal(DigestGatherStatus.TemplateNotLive, notLive.Status);
        Assert.Equal(DigestGatherStatus.Queued, live.Status);
        Assert.Equal(1, live.Items);
        Assert.Equal(DigestGatherStatus.AlreadyDone, nextPass.Status);
        Assert.Equal([new DateOnly(2033, 4, 25)], await RunDatesAsync(DigestCadence.Daily));
        Assert.NotNull(await GatheredIntoAsync(waiting));
    }

    [Fact]
    public async Task RunAsync_ADailyDatabaseFailure_RollsBack_AndWeeklyStillRunsOnTheSameContext()
    {
        await HeldChangeAsync(DigestCadence.Daily);
        var weeklyChange = await HeldChangeAsync(DigestCadence.Weekly);
        await using var ctx = fixture.CreateContext();
        var calls = 0;
        var gatherer = new NotificationDigestGatherer(ctx, Settings(), new FakeClock(Utc(5, 2, 8)))
        {
            // Throws inside the daily transaction, after the advisory lock was taken.
            BeforeSubscriberLock = () => ++calls == 1
                ? throw new InvalidOperationException("lost the connection")
                : Task.CompletedTask
        };

        var results = await gatherer.RunAsync();

        Assert.Equal(DigestGatherStatus.Failed, results[0].Status);
        Assert.Equal(DigestGatherStatus.Queued, results[1].Status);
        Assert.Empty(await RunDatesAsync(DigestCadence.Daily));
        Assert.NotNull(await GatheredIntoAsync(weeklyChange));
    }
}
