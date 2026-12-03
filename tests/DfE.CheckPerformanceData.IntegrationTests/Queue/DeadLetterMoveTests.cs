using System.Data.Common;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Infrastructure.Queue;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DfE.CheckPerformanceData.IntegrationTests.Queue;

// The dead-letter copy and the removal of the queue row commit together. A failed removal must not
// leave a copy behind: it would block every later try on the dead-letter primary key.
[Collection(nameof(PostgresCollection))]
public sealed class DeadLetterMoveTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string QueueRowRemoval = "DELETE FROM queue_messages";

    private readonly PostgresFixture _fixture = fixture;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => QueueTestData.ResetAsync(_fixture);

    private async Task<Guid> SeedClaimedMessageAsync()
    {
        await QueueTestData.ResetAsync(_fixture);
        await using var ctx = _fixture.CreateContext();
        var queue = new PostgresQueueService(ctx);
        await queue.EnqueueAsync(QueueOptions.RulesEngineQueue, new { Reference = "MOVE" });
        var taken = await queue.DequeueAsync(QueueOptions.RulesEngineQueue);
        return taken!.Id;
    }

    private async Task<(int DeadLetters, int QueueRows)> CountRowsAsync(Guid id)
    {
        await using var verify = _fixture.CreateContext();
        return (await verify.DeadLetters.CountAsync(d => d.Id == id),
            await verify.QueueMessages.CountAsync(m => m.Id == id));
    }

    [Fact]
    public async Task A_failed_removal_keeps_no_dead_letter_and_leaves_the_message_on_the_queue()
    {
        var id = await SeedClaimedMessageAsync();
        var interceptor = new ThrowOnFirstCommandInterceptor(QueueRowRemoval);
        await using (var failing = _fixture.CreateRetryingContext(interceptor))
        {
            await Assert.ThrowsAsync<ProbeFailureException>(() =>
                new PostgresQueueService(failing).DeadLetterAsync(id, "test"));
        }

        Assert.Equal(1, interceptor.Matches);
        Assert.Equal((0, 1), await CountRowsAsync(id));

        await using var clean = _fixture.CreateContext();
        Assert.True(await new PostgresQueueService(clean).DeadLetterAsync(id, "test"));
        Assert.Equal((1, 0), await CountRowsAsync(id));
    }

    [Fact]
    public async Task A_removal_retried_after_a_transient_fault_moves_the_message_once()
    {
        var id = await SeedClaimedMessageAsync();
        var interceptor = new FailFirstCommandInterceptor(QueueRowRemoval);
        await using var ctx = _fixture.CreateRetryingContext(interceptor);

        Assert.True(await new PostgresQueueService(ctx).DeadLetterAsync(id, "test"));

        Assert.Equal(2, interceptor.Matches);
        Assert.Equal((1, 0), await CountRowsAsync(id));
    }

    [Fact]
    public async Task A_move_whose_commit_succeeded_but_was_retried_is_reported_as_moved()
    {
        var id = await SeedClaimedMessageAsync();
        var interceptor = new FailFirstCommittedInterceptor();
        await using var ctx = _fixture.CreateRetryingContext(interceptor);

        Assert.True(await new PostgresQueueService(ctx).DeadLetterAsync(id, "test"));

        Assert.Equal(2, interceptor.Commits);
        Assert.Equal((1, 0), await CountRowsAsync(id));
    }

    private sealed class ProbeFailureException : Exception;

    private sealed class ThrowOnFirstCommandInterceptor(string fragment) : DbCommandInterceptor
    {
        private int _matches;

        public int Matches => _matches;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(fragment, StringComparison.Ordinal)
                && Interlocked.Increment(ref _matches) == 1)
            {
                throw new ProbeFailureException();
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
