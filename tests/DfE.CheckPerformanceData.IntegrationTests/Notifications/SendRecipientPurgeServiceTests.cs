using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Deleting the recipient rows of old sends. The dangerous mistakes are deleting a row that the
/// outbox still has to send, or a row of a send that has not finished, so most tests prove what is
/// kept. The cutoff is years in the past, so no other test's send can match it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SendRecipientPurgeServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Cutoff = new(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly List<Guid> _sendIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
    }

    private async Task<Guid> SeedSendAsync(DateTime? completedAtUtc, params string[] statuses) =>
        await SeedSendAsync(completedAtUtc, sentAtUtc: null, statuses);

    private async Task<Guid> SeedSendAsync(DateTime? completedAtUtc, DateTime? sentAtUtc, params string[] statuses)
    {
        var id = Guid.NewGuid();
        _sendIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", Subject = "Old send", CreatedAtUtc = Cutoff.AddYears(-1),
            RecipientCount = statuses.Length, CompletedAtUtc = completedAtUtc
        });
        foreach (var status in statuses)
        {
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = id, Status = status, CreatedAtUtc = Cutoff.AddYears(-1),
                SentAtUtc = sentAtUtc
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<List<string>> RemainingAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .Select(r => r.Status).OrderBy(s => s).ToListAsync();
    }

    private async Task<DateTime?> PurgedAtAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.NotificationSends.Where(s => s.Id == sendId)
            .Select(s => s.RecipientsPurgedAtUtc).SingleAsync();
    }

    private async Task<int> PurgeAsync(int batchSize = 1000, CancellationToken cancellationToken = default)
    {
        await using var ctx = fixture.CreateContext();
        return await new SendRecipientPurgeService(ctx, batchSize).PurgeAsync(Cutoff, cancellationToken);
    }

    [Fact]
    public async Task Purge_DeletesTheRowsOfASendThatFinishedBeforeTheCutoff_AndRecordsWhen()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Sent", "Failed", "Skipped");

        var deleted = await PurgeAsync();

        Assert.Equal(3, deleted);
        Assert.Empty(await RemainingAsync(old));
        Assert.NotNull(await PurgedAtAsync(old));
    }

    // A resend of an old send sets sent_at_utc again while completed_at_utc stays old. The row's
    // retention starts from the resend, so it is not deleted the day after.
    [Fact]
    public async Task Purge_KeepsARowThatWasResentAfterTheCutoff_AndDeletesOneSentBefore()
    {
        var resent = await SeedSendAsync(Cutoff.AddDays(-1), Cutoff.AddDays(30), "Sent");
        var notResent = await SeedSendAsync(Cutoff.AddDays(-1), Cutoff.AddDays(-5), "Sent");

        await PurgeAsync();

        Assert.Equal(["Sent"], await RemainingAsync(resent));
        Assert.Empty(await RemainingAsync(notResent));
    }

    [Fact]
    public async Task Purge_KeepsSendsThatFinishedAtOrAfterTheCutoff_OrHaveNotFinished()
    {
        var atCutoff = await SeedSendAsync(Cutoff, "Sent");
        var later = await SeedSendAsync(Cutoff.AddDays(1), "Sent");
        var unfinished = await SeedSendAsync(null, "Sent", "Pending");

        Assert.Equal(0, await PurgeAsync());

        Assert.Equal(["Sent"], await RemainingAsync(atCutoff));
        Assert.Equal(["Sent"], await RemainingAsync(later));
        Assert.Equal(["Pending", "Sent"], await RemainingAsync(unfinished));
        Assert.Null(await PurgedAtAsync(atCutoff));
        Assert.Null(await PurgedAtAsync(later));
        Assert.Null(await PurgedAtAsync(unfinished));
    }

    // A finished send has no waiting or in-progress row. If one is there anyway, the outbox can
    // still take it, so it stays.
    [Fact]
    public async Task Purge_NeverDeletesAWaitingOrInProgressRow()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Sent", "Pending", "Sending");

        Assert.Equal(1, await PurgeAsync());

        Assert.Equal(["Pending", "Sending"], await RemainingAsync(old));
    }

    [Fact]
    public async Task Purge_WithMoreRowsThanOneBatch_DeletesThemAll()
    {
        var first = await SeedSendAsync(Cutoff.AddDays(-2), "Sent", "Sent", "Sent", "Sent");
        var second = await SeedSendAsync(Cutoff.AddDays(-1), "Sent", "Failed", "Skipped");

        Assert.Equal(7, await PurgeAsync(batchSize: 3));

        Assert.Empty(await RemainingAsync(first));
        Assert.Empty(await RemainingAsync(second));
        Assert.NotNull(await PurgedAtAsync(first));
        Assert.NotNull(await PurgedAtAsync(second));
    }

    [Fact]
    public async Task Purge_WhenAlreadyCancelled_ThrowsAndDeletesNothing()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Sent");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PurgeAsync(cancellationToken: cts.Token));

        Assert.Equal(["Sent"], await RemainingAsync(old));
        Assert.Null(await PurgedAtAsync(old));
    }

    // Cancels the run once the first batch has gone, as a worker stop would.
    private sealed class CancelAfterFirstBatch(CancellationTokenSource cts) : DbCommandInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("WITH gone AS", StringComparison.Ordinal)) cts.Cancel();
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Purge_StoppedBetweenBatches_KeepsTheFirstBatchDeleted_AndLeavesTheRestForTheNextRun()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Sent", "Sent", "Sent", "Sent", "Sent");
        using var cts = new CancellationTokenSource();

        await using (var ctx = fixture.CreateRetryingContext(new CancelAfterFirstBatch(cts)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new SendRecipientPurgeService(ctx, batchSize: 2).PurgeAsync(Cutoff, cts.Token));
        }

        Assert.Equal(3, (await RemainingAsync(old)).Count);
        Assert.NotNull(await PurgedAtAsync(old));

        Assert.Equal(3, await PurgeAsync());
        Assert.Empty(await RemainingAsync(old));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Purge_WithABatchSizeBelowOne_Throws(int batchSize)
    {
        await using var ctx = fixture.CreateContext();

        Assert.Throws<ArgumentOutOfRangeException>(() => new SendRecipientPurgeService(ctx, batchSize));
    }

    // "Retry failed emails" makes a Failed row Pending while the purge runs. The purge chose the
    // row while it was Failed, waits for the retry's lock, and must then see it is Pending.
    [Fact]
    public async Task Purge_DoesNotDeleteARowThatARetryMadePendingWhileThePurgeRan()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Failed");

        await using var retry = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await retry.OpenAsync();
        await using var retryTx = await retry.BeginTransactionAsync();
        await using (var command = new Npgsql.NpgsqlCommand(
            "UPDATE notification_send_recipients SET status = 'Pending' WHERE notification_send_id = @id",
            retry, retryTx))
        {
            command.Parameters.AddWithValue("id", old);
            await command.ExecuteNonQueryAsync();
        }

        var purge = PurgeAsync();
        await WaitUntilBlockedOnAsync("notification_send_recipients");
        await retryTx.CommitAsync();
        await purge;

        Assert.Equal(["Pending"], await RemainingAsync(old));
    }

    // Polls pg_stat_activity until a backend waits for a row lock on the table, rather than
    // trusting a fixed delay. Bounded, so a statement that never waits fails the test.
    private async Task WaitUntilBlockedOnAsync(string table)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var poll = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
            await poll.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE @table", poll);
            command.Parameters.AddWithValue("table", $"%DELETE FROM {table}%");
            if ((long)(await command.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        Assert.Fail($"The purge never waited for a lock on {table}");
    }

    // The send history reads its counts from the rows. After the purge it says the details went.
    [Fact]
    public async Task History_ForAPurgedSend_CarriesWhenItsRecipientDetailsWereDeleted()
    {
        var old = await SeedSendAsync(Cutoff.AddDays(-1), "Sent");
        var kept = await SeedSendAsync(Cutoff.AddDays(1), "Sent");
        await PurgeAsync();

        await using var ctx = fixture.CreateContext();
        var history = new NotificationSendHistory(ctx);
        Assert.NotNull((await history.GetAsync(old))!.RecipientsPurgedAtUtc);
        Assert.Null((await history.GetAsync(kept))!.RecipientsPurgedAtUtc);
    }
}
