using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class ContactConsumerTests
{
    [Fact]
    public async Task A_queued_message_is_read_and_sent()
    {
        var service = Substitute.For<IContactSubmissionService>();
        var consumer = new ContactConsumer(Substitute.For<IQueueService>(), service);
        var submissionId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new ContactTicketMessage { SubmissionId = submissionId, QueryType = "sign_up" });

        await consumer.ProcessMessageBodyAsync(payload, CancellationToken.None);

        await service.Received(1).SendQueuedAsync(
            Arg.Is<ContactTicketMessage>(m => m.SubmissionId == submissionId && m.QueryType == "sign_up"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_message_that_is_not_JSON_throws_so_the_queue_retries_it()
    {
        var consumer = new ContactConsumer(Substitute.For<IQueueService>(), Substitute.For<IContactSubmissionService>());

        await Assert.ThrowsAnyAsync<JsonException>(() => consumer.ProcessMessageBodyAsync("not json", CancellationToken.None));
    }

    [Fact]
    public async Task A_message_that_is_dead_lettered_is_marked_failed()
    {
        var queue = Substitute.For<IQueueService>();
        var service = Substitute.For<IContactSubmissionService>();
        var submissionId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new ContactTicketMessage { SubmissionId = submissionId });
        service.SendQueuedAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("Zendesk down"));

        // The last allowed attempt, so the base dead-letters the message when it fails.
        var dequeues = 0;
        queue.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<QueueMessage?>(Interlocked.Increment(ref dequeues) == 1
                ? new QueueMessage { Id = Guid.NewGuid(), QueueName = QueueOptions.ContactQueue, Payload = payload, Attempts = 5 }
                : null));

        var consumer = new ContactConsumer(queue, service);
        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (dequeues < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        await cts.CancelAsync();
        await consumer.StopAsync(CancellationToken.None);

        await service.Received(1).MarkFailedAsync(submissionId, Arg.Any<CancellationToken>());
    }
}
