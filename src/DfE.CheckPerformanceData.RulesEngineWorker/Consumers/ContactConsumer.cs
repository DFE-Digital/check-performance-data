using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.Queue;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Consumers;

/// <summary>
/// Sends the Contact us tickets that Zendesk did not accept when the user submitted the form.
/// A failure throws, so the queue retries the message and then dead-letters it. Zendesk keeps
/// one ticket for one idempotency key (the submission id), so a retry makes no second ticket.
/// </summary>
public sealed class ContactConsumer : ConsumerBase
{
    private IContactSubmissionService _submissionService;

    // Test constructor: the service is injected directly. Internal so DI never sees it.
    internal ContactConsumer(IQueueService queueService, IContactSubmissionService submissionService)
        : base(queueService, Options.Create(new QueueOptions()), NullLogger<ContactConsumer>.Instance)
    {
        _submissionService = submissionService;
    }

    // Hosting constructor: the scoped service comes from the scope of each message.
    public ContactConsumer(
        IServiceScopeFactory scopeFactory,
        IOptions<QueueOptions> options,
        ILogger<ContactConsumer> logger)
        : base(scopeFactory, options, logger)
    {
        _submissionService = null!;
    }

    protected override string QueueName => QueueOptions.ContactQueue;

    // A contact message has no request reference number, so it records no metric.
    protected override MetricDescription? DescribeMetric(string payload, bool deadLettered) => null;

    protected override Task ProcessMessageBodyAsync(
        string messageBody, IServiceProvider? services, CancellationToken cancellationToken)
    {
        if (services is not null)
            _submissionService = services.GetRequiredService<IContactSubmissionService>();

        return ProcessMessageBodyAsync(messageBody, cancellationToken);
    }

    // The message is on the dead-letter list now. The admin Contact us messages page shows it
    // as failed.
    protected override async Task OnDeadLetteredAsync(string payload, IServiceProvider? services, CancellationToken cancellationToken)
    {
        if (services is not null)
            _submissionService = services.GetRequiredService<IContactSubmissionService>();

        var message = JsonSerializer.Deserialize<ContactTicketMessage>(payload);
        if (message is not null)
            await _submissionService.MarkFailedAsync(message.SubmissionId, cancellationToken);
    }

    public override async Task ProcessMessageBodyAsync(string messageBody, CancellationToken cancellationToken)
    {
        var message = JsonSerializer.Deserialize<ContactTicketMessage>(messageBody)
            ?? throw new InvalidOperationException("Failed to parse the Contact us message.");

        await _submissionService.SendQueuedAsync(message, cancellationToken);
    }
}
