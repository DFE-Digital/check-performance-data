using System.Data.Common;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The advisory lock makes a second gather wait, so two gathers in one database never reach the
/// unique index on (cadence, period). A replica that does not take the lock can. Here an
/// interceptor commits a rival run row for the same period on its own connection, just before
/// the gather writes its run. The gather then gets a unique violation. It must report the period
/// as done, write no summary and leave the held changes for the rival.
/// Every test uses dates in 2033; the clock is a fake.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDigestGatherInsertRaceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2033, 3, 10, 8, 5, 0, TimeSpan.Zero);
    private static readonly DateOnly Period = new(2033, 3, 10);

    private readonly List<Guid> _createdTemplateIds = [];
    private Guid _pageId;
    private Guid _subscriberId;

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Commits a rival run row on another connection before the first run INSERT runs.</summary>
    private sealed class RivalRunInterceptor(string connectionString) : DbCommandInterceptor
    {
        public int RivalsWritten { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (RivalsWritten == 0
                && command.CommandText.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("notification_digest_runs", StringComparison.Ordinal))
            {
                await using var rival = new NpgsqlConnection(connectionString);
                await rival.OpenAsync(cancellationToken);
                await using var insert = rival.CreateCommand();
                insert.CommandText = """
                    INSERT INTO notification_digest_runs (id, cadence, period_date, created_at_utc)
                    VALUES (@id, @cadence, @period, @created)
                    """;
                insert.Parameters.AddWithValue("id", Guid.NewGuid());
                insert.Parameters.AddWithValue("cadence", DigestCadence.Daily);
                insert.Parameters.AddWithValue("period", Period);
                insert.Parameters.AddWithValue("created", Now.UtcDateTime);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                RivalsWritten++;
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var seed = new EmailTemplateService(ctx, null, new FakeClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var before = await ctx.EmailTemplates.Select(t => t.Id).ToListAsync();
        await seed.EnsureSystemTemplatesAsync();
        _createdTemplateIds.AddRange((await ctx.EmailTemplates.Select(t => t.Id).ToListAsync()).Except(before));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId == _pageId || s.CreatedAtUtc == Now.UtcDateTime).Select(s => s.Id).ToListAsync();
        await ctx.NotificationDigestRuns.Where(r => r.PeriodDate.Year == 2033).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => s.SubscriberId == _subscriberId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => s.Id == _subscriberId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
        await ctx.EmailTemplateEvents.Where(e => _createdTemplateIds.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _createdTemplateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _createdTemplateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> HeldDailyChangeAsync()
    {
        _pageId = Guid.NewGuid();
        _subscriberId = Guid.NewGuid();
        var slug = _pageId.ToString("N")[..12];
        await using (var ctx = fixture.CreateContext())
        {
            ctx.PageNodes.Add(new PageNode
            {
                Id = _pageId, Segment = slug, Path = $"digest-race-{slug}", Title = "Digest race page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            ctx.Subscribers.Add(new Subscriber
            {
                Id = _subscriberId, UserSub = $"dsi-{_subscriberId:N}", EmailNormalised = $"{_subscriberId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                DigestCadence = DigestCadence.Daily
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = _subscriberId, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var outboxCtx = fixture.CreateContext();
        return (await new NotificationOutbox(outboxCtx).EnqueuePageChangeAsync(
            _pageId, "Page updated", null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
    }

    private static ISettingService Settings()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(8);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(1);
        return settings;
    }

    [Fact]
    public async Task Gather_WhenARivalWritesThePeriodFirst_ReportsAlreadyDone_AndWritesNoSummary()
    {
        var pageSend = await HeldDailyChangeAsync();
        var rival = new RivalRunInterceptor(fixture.ConnectionString);
        await using var ctx = fixture.CreateRetryingContext(rival);

        var result = await new NotificationDigestGatherer(ctx, Settings(), new FakeClock(Now))
            .RunCadenceAsync(DigestCadence.Daily);

        Assert.Equal(1, rival.RivalsWritten);
        Assert.Equal(DigestGatherStatus.AlreadyDone, result.Status);
        Assert.Null(result.SendId);
        await using var verify = fixture.CreateContext();
        var run = await verify.NotificationDigestRuns.SingleAsync(r => r.Cadence == DigestCadence.Daily && r.PeriodDate == Period);
        Assert.Null(run.NotificationSendId);
        Assert.Equal(0, await verify.NotificationSends.CountAsync(
            s => s.Kind == NotificationSendKinds.DailyDigest && s.CreatedAtUtc == Now.UtcDateTime));
        Assert.Null((await verify.NotificationDigestItems.SingleAsync(i => i.NotificationSendId == pageSend)).DigestRecipientId);
    }
}
