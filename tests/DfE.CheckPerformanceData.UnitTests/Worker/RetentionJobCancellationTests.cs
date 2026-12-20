using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.ContentStaging;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

// A worker that is told to stop part-way through a purge must stop, not finish the job, and must
// not report a purge it did not complete. Each purge below deletes whole batches and checks its
// token between them, as the real services do. The tests cancel inside the first batch and check
// three things: the run ends with OperationCanceledException, no batch is half deleted, and the
// rows it did not reach are still there for the next run.
public class RetentionJobCancellationTests
{
    private const int TotalRows = 10;
    private const int BatchSize = 4;

    private readonly CapturingLogger _logger = new();
    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 9, 30, 0, TimeSpan.Zero));
    private readonly CancellationTokenSource _cts = new();

    private static IServiceScopeFactory Scopes => Substitute.For<IServiceScopeFactory>();

    private BatchedRows NewRows() => new(TotalRows, BatchSize, _cts);

    private void AssertStoppedBetweenBatches(BatchedRows rows)
    {
        // One whole batch went; the other six rows are untouched.
        Assert.Equal(TotalRows - BatchSize, rows.Remaining);
        Assert.Equal(1, rows.BatchesDeleted);
        // The run did not claim a purge it never finished.
        Assert.DoesNotContain(_logger.Messages, message => message.Contains("Purged", StringComparison.Ordinal)
            || message.Contains("Deleted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmailLogRetention_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var emailLog = Substitute.For<IEmailLog>();
        _settings.GetIntAsync(SettingKeys.NotificationsEmailLogRetentionDays).Returns(30);
        emailLog.PurgeOlderThanAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new EmailLogRetentionJob(Scopes, new TestLogger<EmailLogRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, emailLog, _clock, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task UnconfirmedSignupPurge_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var purge = Substitute.For<IUnconfirmedSignupPurgeService>();
        _settings.GetBoolAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled).Returns(true);
        _settings.GetIntAsync(SettingKeys.NotificationsUnconfirmedSignupPurgeDays).Returns(7);
        purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(async call => new UnconfirmedSignupPurgeResult(
                await rows.PurgeAsync(call.Arg<CancellationToken>()), 0, 0));

        var job = new UnconfirmedSignupPurgeJob(Scopes, new TestLogger<UnconfirmedSignupPurgeJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, purge, _clock, new NotificationAbuseSettings().ConfirmationLifetime, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task RateLimitPurge_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var purge = Substitute.For<IRateLimitPurgeService>();
        purge.PurgeEndedWindowsAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new RateLimitPurgeJob(Scopes, new TestLogger<RateLimitPurgeJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(purge, new NotificationAbuseSettings(), _clock, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task SubscriberTokenPurge_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var purge = Substitute.For<ISubscriberTokenPurgeService>();
        purge.PurgeExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new SubscriberTokenPurgeJob(Scopes, new TestLogger<SubscriberTokenPurgeJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(purge, _clock, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task SendRecipientPurge_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var purge = Substitute.For<ISendRecipientPurgeService>();
        _settings.GetIntAsync(SettingKeys.NotificationsSendRecipientRetentionDays).Returns(400);
        purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new SendRecipientPurgeJob(Scopes, new TestLogger<SendRecipientPurgeJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, purge, _clock, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task NotificationHistoryPurge_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var purge = Substitute.For<INotificationHistoryPurgeService>();
        _settings.GetIntAsync(SettingKeys.NotificationsHistoryRetentionDays).Returns(730);
        purge.PurgeAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(async call => new NotificationHistoryPurgeResult(0, await rows.PurgeAsync(call.Arg<CancellationToken>())));

        var job = new NotificationHistoryPurgeJob(Scopes, new TestLogger<NotificationHistoryPurgeJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, purge, _clock, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task ContentStagingSessionRetention_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var sessions = Substitute.For<IContentStagingSessionStore>();
        sessions.PurgeExpiredAsync(Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new ContentStagingSessionRetentionJob(Scopes, new TestLogger<ContentStagingSessionRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(sessions, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task MetricsRetention_CancelledBetweenBatches_StopsAndLeavesTheRest()
    {
        var rows = NewRows();
        var sink = Substitute.For<IMetricsSink>();
        _settings.GetIntAsync(SettingKeys.MetricsRetentionDays).Returns(7);
        sink.PurgeExpiredAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new MetricsRetentionJob(Scopes, new TestLogger<MetricsRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, sink, _cts.Token));

        AssertStoppedBetweenBatches(rows);
    }

    [Fact]
    public async Task SearchAnalyticsRetention_CancelledDuringTheEventsPurge_StopsAndLeavesTheMessagesAlone()
    {
        var events = NewRows();
        var messages = new BatchedRows(TotalRows, BatchSize, new CancellationTokenSource());
        var sink = Substitute.For<ISearchAnalyticsSink>();
        var messageService = Substitute.For<ISearchMessageService>();
        _settings.GetIntAsync(Arg.Any<string>()).Returns(30);
        sink.PurgeExpiredAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call => events.PurgeAsync(call.Arg<CancellationToken>()));
        messageService.PurgeExpiredMessagesAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call => messages.PurgeAsync(call.Arg<CancellationToken>()));

        var job = new SearchAnalyticsRetentionJob(Scopes, new TestLogger<SearchAnalyticsRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, sink, messageService, _cts.Token));

        AssertStoppedBetweenBatches(events);
        Assert.Equal(TotalRows, messages.Remaining);
    }

    // The events purge finishes, then the stop arrives. The second purge must not start.
    [Fact]
    public async Task SearchAnalyticsRetention_CancelledBetweenThePurges_DoesNotStartTheSecond()
    {
        var sink = Substitute.For<ISearchAnalyticsSink>();
        var messageService = Substitute.For<ISearchMessageService>();
        _settings.GetIntAsync(Arg.Any<string>()).Returns(30);
        sink.PurgeExpiredAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _cts.Cancel();
                return Task.FromResult(TotalRows);
            });
        var job = new SearchAnalyticsRetentionJob(Scopes, new TestLogger<SearchAnalyticsRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, sink, messageService, _cts.Token));

        await messageService.DidNotReceiveWithAnyArgs().PurgeExpiredMessagesAsync(default, default);
    }

    [Fact]
    public async Task DlqRetention_CancelledDuringThePurge_ReadsNoDepthAndSendsNoAlert()
    {
        var rows = NewRows();
        var queue = Substitute.For<IQueueAdminService>();
        var notify = Substitute.For<INotifyService>();
        _settings.GetIntAsync(SettingKeys.DlqRetentionDays).Returns(30);
        queue.PurgeExpiredAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call => rows.PurgeAsync(call.Arg<CancellationToken>()));
        var job = new DlqRetentionJob(Scopes, new TestLogger<DlqRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, queue, notify, ClaimingThrottle(), _cts.Token));

        AssertStoppedBetweenBatches(rows);
        await queue.DidNotReceiveWithAnyArgs().GetDlqCountAsync(default);
        await notify.DidNotReceiveWithAnyArgs().SendDlqThresholdEmailAsync(default!, default, default);
    }

    // The alert goes to each configured address in turn. A stop part-way must not be swallowed
    // by the "one bad address" handler, and the addresses it did not reach must stay unsent.
    [Fact]
    public async Task DlqRetention_CancelledBetweenAlertRecipients_StopsAndSendsNoMore()
    {
        var queue = Substitute.For<IQueueAdminService>();
        var notify = Substitute.For<INotifyService>();
        _settings.GetIntAsync(SettingKeys.DlqRetentionDays).Returns(0);
        _settings.GetIntAsync(SettingKeys.DlqAlertThreshold).Returns(1);
        _settings.GetValueAsync(SettingKeys.DlqAlertRecipients).Returns("a@example.test,b@example.test,c@example.test");
        queue.GetDlqCountAsync(Arg.Any<CancellationToken>()).Returns(5);
        var sent = new List<string>();
        notify.SendDlqThresholdEmailAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(call =>
            {
                sent.Add(call.Arg<string>());
                _cts.Cancel();
                return Task.FromResult(true);
            });
        var job = new DlqRetentionJob(Scopes, new TestLogger<DlqRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, queue, notify, ClaimingThrottle(), _cts.Token));

        Assert.Equal(["a@example.test"], sent);
    }

    // A stop that arrives while the last alert is being sent ends the run as a stop. The "one bad
    // address" handler must not log it as a failed send and then let the run finish normally.
    [Fact]
    public async Task DlqRetention_StoppedDuringTheLastAlert_EndsAsAStopAndLogsNoFailedSend()
    {
        var queue = Substitute.For<IQueueAdminService>();
        var notify = Substitute.For<INotifyService>();
        _settings.GetIntAsync(SettingKeys.DlqRetentionDays).Returns(0);
        _settings.GetIntAsync(SettingKeys.DlqAlertThreshold).Returns(1);
        _settings.GetValueAsync(SettingKeys.DlqAlertRecipients).Returns("a@example.test");
        queue.GetDlqCountAsync(Arg.Any<CancellationToken>()).Returns(5);
        notify.SendDlqThresholdEmailAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(_ => CancelThenStop());
        var job = new DlqRetentionJob(Scopes, new TestLogger<DlqRetentionJob>(_logger));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, queue, notify, ClaimingThrottle(), _cts.Token));

        Assert.DoesNotContain(_logger.Messages, m => m.Contains("Failed to send the dead-letter alert"));

        // Typed Task<bool> on purpose: an async lambda that only throws is a plain Task, which the
        // substitute cannot hand back for the Task<bool> send.
        async Task<bool> CancelThenStop()
        {
            await _cts.CancelAsync();
            throw new OperationCanceledException(_cts.Token);
        }
    }

    // A throttle that always lets the alert go, so these tests reach the send loop.
    private static IDeadLetterAlertThrottle ClaimingThrottle()
    {
        var throttle = Substitute.For<IDeadLetterAlertThrottle>();
        throttle.TryClaimAsync(Arg.Any<DateTime>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);
        return throttle;
    }

    // Deletes in whole batches and checks the token before each one, like the real purges. The
    // token source is cancelled inside the first batch.
    private sealed class BatchedRows(int total, int batchSize, CancellationTokenSource cancelDuringFirstBatch)
    {
        public int Remaining { get; private set; } = total;
        public int BatchesDeleted { get; private set; }

        public async Task<int> PurgeAsync(CancellationToken cancellationToken)
        {
            var purged = 0;
            while (Remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = Math.Min(batchSize, Remaining);
                await Task.Yield();
                Remaining -= batch;
                BatchesDeleted++;
                purged += batch;
                if (BatchesDeleted == 1) await cancelDuringFirstBatch.CancelAsync();
            }

            return purged;
        }
    }

    private sealed class CapturingLogger
    {
        public List<string> Messages { get; } = [];
    }

    private sealed class TestLogger<T>(CapturingLogger sink) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            sink.Messages.Add(formatter(state, exception));
    }
}
