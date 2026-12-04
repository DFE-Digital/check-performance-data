using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

/// <summary>
/// A failure while processing one message must not tear down the consumer host:
/// the dequeue loop logs the error, leaves the message for retry/DLQ, and carries
/// on claiming the next message.
/// </summary>
public sealed class ConsumerResilienceTests
{
    [Fact]
    public async Task ProcessingThrow_DoesNotCrashLoop_AndKeepsPolling()
    {
        var queueService = Substitute.For<IQueueService>();

        var poisonMessage = new QueueMessage
        {
            Id = Guid.NewGuid(),
            QueueName = "test-queue",
            Payload = "poison",
            Attempts = 1,
        };

        // First dequeue hands back a message whose processing throws; every later
        // dequeue returns null (empty queue). A crash on the throw would stop the loop
        // before any further dequeue.
        var dequeueCount = 0;
        queueService.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<QueueMessage?>(
                Interlocked.Increment(ref dequeueCount) == 1 ? poisonMessage : null));

        var options = Options.Create(new QueueOptions
        {
            RetryDelay = TimeSpan.Zero,
            MaxAttempts = 5,
        });

        var consumer = new ThrowingConsumer(queueService, options);

        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);

        // Give the loop room to process the poison message and poll again.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (dequeueCount < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await consumer.StopAsync(CancellationToken.None);

        Assert.True(dequeueCount >= 2, "loop should keep polling after a processing failure");
        // The poison message was below MaxAttempts, so it is left for retry, not acked.
        await queueService.DidNotReceive().AckAsync(poisonMessage.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessingThrow_AtAttemptCap_DeadLettersTheMessage()
    {
        var queueService = Substitute.For<IQueueService>();

        var poisonMessage = new QueueMessage
        {
            Id = Guid.NewGuid(),
            QueueName = "test-queue",
            Payload = "poison",
            Attempts = 5,
        };

        var dequeueCount = 0;
        queueService.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<QueueMessage?>(
                Interlocked.Increment(ref dequeueCount) == 1 ? poisonMessage : null));

        var options = Options.Create(new QueueOptions
        {
            RetryDelay = TimeSpan.Zero,
            MaxAttempts = 5,
        });

        var consumer = new ThrowingConsumer(queueService, options);

        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (dequeueCount < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await consumer.StopAsync(CancellationToken.None);

        await queueService.Received().DeadLetterAsync(poisonMessage.Id, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeadLetterReason_DoesNotCarry_RawExceptionMessage()
    {
        var queueService = Substitute.For<IQueueService>();

        var poisonMessage = new QueueMessage
        {
            Id = Guid.NewGuid(),
            QueueName = "test-queue",
            Payload = "poison",
            Attempts = 5,
        };

        var dequeueCount = 0;
        queueService.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<QueueMessage?>(
                Interlocked.Increment(ref dequeueCount) == 1 ? poisonMessage : null));

        string? capturedReason = null;
        await queueService.DeadLetterAsync(poisonMessage.Id, Arg.Do<string>(r => capturedReason = r), Arg.Any<CancellationToken>());

        var options = Options.Create(new QueueOptions { RetryDelay = TimeSpan.Zero, MaxAttempts = 5 });

        // The thrown exception's message carries a pupil identifier (e.g. an unparseable
        // pupil field surfaced into the message). That detail must never reach the DLQ reason,
        // which is rendered unredacted on the dead-letter list view with no audit gate.
        const string pupilBearingDetail = "UPN X999888777666 for pupil Jane Doe is invalid";
        var consumer = new ThrowingConsumer(queueService, options, pupilBearingDetail);

        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (dequeueCount < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await consumer.StopAsync(CancellationToken.None);

        Assert.NotNull(capturedReason);
        Assert.DoesNotContain("X999888777666", capturedReason);
        Assert.DoesNotContain("Jane Doe", capturedReason);
        // The exception type is still recorded so operators can triage the failure class.
        Assert.Contains(nameof(InvalidOperationException), capturedReason);
    }

    private static readonly Guid PoisonMessageId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public async Task ProcessingThrow_LogsTheNamedFailureEvent_WithTheQueue()
    {
        var logger = await RunPoisonMessageAsync(attempts: 1);

        var entry = Assert.Single(logger.Entries, e => e.EventId == OperationalLog.ProcessingFailed);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("MessageProcessingFailed", entry.EventId.Name);
        Assert.Equal(5001, entry.EventId.Id);
        Assert.Equal(new[] { "Attempt", "MessageId", "Queue" }, entry.PropertyNames);
        Assert.IsType<InvalidOperationException>(entry.Exception);
        Assert.Equal(
            $"Failed to process message {PoisonMessageId} on test-queue (attempt 1)",
            entry.Message.Replace("\"", string.Empty));
        Assert.DoesNotContain(logger.Entries, e => e.EventId == OperationalLog.DeadLettered);
    }

    [Fact]
    public async Task ProcessingThrow_AtAttemptCap_LogsTheNamedDeadLetterEvent_WithoutTheExceptionText()
    {
        var logger = await RunPoisonMessageAsync(attempts: 5, exceptionMessage: "detail-that-must-not-leak");

        var entry = Assert.Single(logger.Entries, e => e.EventId == OperationalLog.DeadLettered);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("MessageDeadLettered", entry.EventId.Name);
        Assert.Equal(5002, entry.EventId.Id);
        Assert.Equal(new[] { "Attempts", "FailureType", "MessageId", "Queue" }, entry.PropertyNames);
        Assert.Null(entry.Exception);
        Assert.Contains(PoisonMessageId.ToString(), entry.Message);
        Assert.Contains("test-queue", entry.Message);
        Assert.Contains(nameof(InvalidOperationException), entry.Message);
        Assert.DoesNotContain("detail-that-must-not-leak", entry.Message);
    }

    [Fact]
    public async Task A_message_another_worker_already_moved_logs_no_dead_letter_event()
    {
        var logger = await RunPoisonMessageAsync(attempts: 5, deadLetter: () => Task.FromResult(false));

        Assert.Contains(logger.Entries, e => e.EventId == OperationalLog.ProcessingFailed);
        Assert.DoesNotContain(logger.Entries, e => e.EventId == OperationalLog.DeadLettered);
    }

    [Fact]
    public async Task A_dead_letter_that_fails_logs_no_dead_letter_event()
    {
        var logger = await RunPoisonMessageAsync(
            attempts: 5,
            deadLetter: () => Task.FromException<bool>(new InvalidOperationException("store unavailable")));

        Assert.DoesNotContain(logger.Entries, e => e.EventId == OperationalLog.DeadLettered);
    }

    [Fact]
    public async Task A_message_another_worker_already_moved_records_no_dead_letter_metric()
    {
        var metricsSink = Substitute.For<IMetricsSink>();

        var logger = await RunPoisonMessageAsync(
            attempts: 5, deadLetter: () => Task.FromResult(false), metricsSink: metricsSink);

        Assert.DoesNotContain(logger.Entries, e => e.EventId == OperationalLog.DeadLettered);
        await metricsSink.DidNotReceive().RecordAsync(Arg.Any<QueueMetricEvent>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_message_this_worker_moved_records_one_dead_letter_metric()
    {
        var metricsSink = Substitute.For<IMetricsSink>();

        await RunPoisonMessageAsync(attempts: 5, metricsSink: metricsSink);

        var metric = Assert.Single(metricsSink.ReceivedCalls()).GetArguments()[0] as QueueMetricEvent;
        Assert.NotNull(metric);
        Assert.Equal(MetricStages.DeadLettered, metric.Stage);
        Assert.Equal(PoisonMessageId, metric.MessageId);
    }

    private static async Task<RecordingLogger<ThrowingConsumer>> RunPoisonMessageAsync(
        int attempts,
        string exceptionMessage = "boom",
        Func<Task<bool>>? deadLetter = null,
        IMetricsSink? metricsSink = null)
    {
        var queueService = Substitute.For<IQueueService>();
        var poisonMessage = new QueueMessage
        {
            Id = PoisonMessageId,
            QueueName = "test-queue",
            Payload = "poison",
            Attempts = attempts,
        };

        var dequeueCount = 0;
        queueService.DequeueAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<QueueMessage?>(
                Interlocked.Increment(ref dequeueCount) == 1 ? poisonMessage : null));
        queueService.DeadLetterAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => (deadLetter ?? (() => Task.FromResult(true)))());

        var options = Options.Create(new QueueOptions { RetryDelay = TimeSpan.Zero, MaxAttempts = 5 });
        var logger = new RecordingLogger<ThrowingConsumer>();
        var consumer = new ThrowingConsumer(queueService, options, exceptionMessage, logger, metricsSink);

        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (dequeueCount < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await cts.CancelAsync();
        await consumer.StopAsync(CancellationToken.None);

        return logger;
    }

    private sealed class ThrowingConsumer : ConsumerBase
    {
        private readonly string _exceptionMessage;

        public ThrowingConsumer(
            IQueueService queueService,
            IOptions<QueueOptions> options,
            string exceptionMessage = "boom",
            ILogger? logger = null,
            IMetricsSink? metricsSink = null)
            : base(queueService, options, logger ?? NullLogger<ThrowingConsumer>.Instance)
        {
            _exceptionMessage = exceptionMessage;
            UseMetricsSink(metricsSink);
        }

        protected override string QueueName => "test-queue";

        protected override MetricDescription? DescribeMetric(string payload, bool deadLettered) =>
            new MetricDescription(MetricStages.Submitted, "REF-1");

        public override Task ProcessMessageBodyAsync(string messageBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(_exceptionMessage);
    }
}
