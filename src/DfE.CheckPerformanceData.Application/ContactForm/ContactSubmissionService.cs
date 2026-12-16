using System.Text.Json;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>Sends Contact us tickets to Zendesk. Infrastructure implements it.</summary>
public interface IContactTicketGateway
{
    /// <summary>Uploads a file and returns its upload token.</summary>
    Task<string> UploadAsync(string fileName, byte[] content, CancellationToken cancellationToken);

    /// <summary>Creates the ticket and returns its id. Zendesk creates one ticket for one
    /// idempotency key, so a retry of a request that did arrive makes no second ticket.</summary>
    Task<long> CreateTicketAsync(CreateTicketRequestDto ticket, string idempotencyKey, CancellationToken cancellationToken);
}

/// <summary>Keeps the files of each Contact us message, for the worker and the admin page.</summary>
public interface IContactAttachmentStore
{
    Task<string> SaveAsync(Guid submissionId, byte[] content, CancellationToken cancellationToken);
    Task<byte[]?> GetAsync(string blobName, CancellationToken cancellationToken);
}

/// <summary>A Contact us ticket that waits on the contact queue, because Zendesk failed.</summary>
public sealed class ContactTicketMessage
{
    public Guid SubmissionId { get; init; }
    public string? QueryType { get; init; }
    public CreateTicketRequestDto Ticket { get; init; } = new();
    public List<QueuedContactAttachment> Attachments { get; init; } = [];
}

public sealed record QueuedContactAttachment(string FileName, string BlobName);

/// <summary>The ticket id, or null when the message is on the queue.</summary>
public sealed record ContactSendResult(long? TicketId)
{
    public bool Queued => TicketId is null;
}

public interface IContactSubmissionService
{
    /// <summary>Creates the ticket now. If Zendesk fails, it puts the message on the contact
    /// queue and returns a result with no ticket id. It throws only when the queue fails too.</summary>
    Task<ContactSendResult> SendAsync(ContactSubmission submission, IReadOnlyList<ContactAttachment> attachments, CancellationToken cancellationToken);

    /// <summary>Sends a queued message. The worker calls it. It throws when Zendesk fails, so the queue retries.</summary>
    Task<long> SendQueuedAsync(ContactTicketMessage message, CancellationToken cancellationToken);

    /// <summary>Records that the worker gave up on a queued message.</summary>
    Task MarkFailedAsync(Guid submissionId, CancellationToken cancellationToken);
}

public sealed class ContactSubmissionService(
    IContactTicketBuilder ticketBuilder,
    IContactTicketGateway gateway,
    IContactAttachmentStore attachmentStore,
    IContactMessageStore messageStore,
    IQueueService queueService,
    TimeProvider timeProvider,
    ILogger<ContactSubmissionService> logger) : IContactSubmissionService
{
    public async Task<ContactSendResult> SendAsync(
        ContactSubmission submission, IReadOnlyList<ContactAttachment> attachments, CancellationToken cancellationToken)
    {
        var submissionId = Guid.NewGuid();
        var ticket = ticketBuilder.Build(submission);

        // The portal keeps every message and its files, so an admin can read them. They are
        // stored before the send, so a message that Zendesk refuses is not lost.
        var stored = new List<ContactMessageAttachment>();
        foreach (var attachment in attachments)
        {
            var blobName = await attachmentStore.SaveAsync(submissionId, attachment.Content, cancellationToken);
            stored.Add(new ContactMessageAttachment(Guid.NewGuid(), attachment.FileName, attachment.Content.LongLength, blobName));
        }

        await messageStore.AddAsync(new ContactMessageRecord
        {
            Id = submissionId,
            SubmittedAtUtc = timeProvider.GetUtcNow().UtcDateTime,
            QueryType = submission.QueryType,
            RequesterName = submission.RequesterName,
            RequesterEmail = submission.RequesterEmail,
            Subject = submission.Subject,
            WasSignedIn = submission.IsSignedIn,
            Status = ContactMessageStatus.Sending,
            Questions = submission.Questions,
            Attachments = stored,
        }, cancellationToken);

        try
        {
            var tokens = new List<string>();
            foreach (var attachment in attachments)
                tokens.Add(await gateway.UploadAsync(attachment.FileName, attachment.Content, cancellationToken));

            ticket.Ticket.Comment!.Uploads = tokens.Count > 0 ? tokens : null;
            var ticketId = await gateway.CreateTicketAsync(ticket, submissionId.ToString(), cancellationToken);
            await messageStore.MarkSentAsync(submissionId, ticketId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

            logger.LogInformation(
                "Contact us ticket {TicketId} created. SubmissionId={SubmissionId} QueryType={QueryType} Files={FileCount}",
                ticketId, submissionId, submission.QueryType, attachments.Count);
            return new ContactSendResult(ticketId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // An HttpClient timeout is a TaskCanceledException, but the request was not cancelled,
            // so the message goes on the queue. A cancelled request ends here with no queue entry.
            // The exception goes to the log, not its request content, so no field value is logged.
            // If the ticket exists but the status update failed, the worker's retry uses the same
            // idempotency key, so Zendesk makes no second ticket.
            logger.LogWarning(ex,
                "Contact us ticket not created. The message goes on the {Queue} queue. SubmissionId={SubmissionId} QueryType={QueryType}",
                QueueOptions.ContactQueue, submissionId, submission.QueryType);
        }

        ticket.Ticket.Comment!.Uploads = null;
        await queueService.EnqueueAsync(QueueOptions.ContactQueue, new ContactTicketMessage
        {
            SubmissionId = submissionId,
            QueryType = submission.QueryType,
            Ticket = ticket,
            Attachments = [.. stored.Select(a => new QueuedContactAttachment(a.FileName, a.BlobName))],
        }, cancellationToken);
        await messageStore.SetStatusAsync(submissionId, ContactMessageStatus.Queued, cancellationToken);

        return new ContactSendResult(null);
    }

    public async Task<long> SendQueuedAsync(ContactTicketMessage message, CancellationToken cancellationToken)
    {
        var ticket = message.Ticket;
        NormaliseCustomFieldValues(ticket.Ticket.CustomFields);

        var tokens = new List<string>();
        foreach (var attachment in message.Attachments)
        {
            var content = await attachmentStore.GetAsync(attachment.BlobName, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"A file of Contact us submission {message.SubmissionId} is not in storage.");
            tokens.Add(await gateway.UploadAsync(attachment.FileName, content, cancellationToken));
        }

        if (ticket.Ticket.Comment is not null)
            ticket.Ticket.Comment.Uploads = tokens.Count > 0 ? tokens : null;

        var ticketId = await gateway.CreateTicketAsync(ticket, message.SubmissionId.ToString(), cancellationToken);
        await messageStore.MarkSentAsync(message.SubmissionId, ticketId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        logger.LogInformation(
            "Queued Contact us ticket {TicketId} created. SubmissionId={SubmissionId} QueryType={QueryType} Files={FileCount}",
            ticketId, message.SubmissionId, message.QueryType, message.Attachments.Count);
        return ticketId;
    }

    public async Task MarkFailedAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        await messageStore.SetStatusAsync(submissionId, ContactMessageStatus.Failed, cancellationToken);
        logger.LogWarning("Contact us message not sent. It is on the dead-letter list. SubmissionId={SubmissionId}", submissionId);
    }

    // A queued message comes back from JSON, so each custom field value is a JsonElement. The
    // Zendesk client serialises with Newtonsoft, which cannot write a JsonElement. Turn each
    // value back into the type that the form made: a string, a long, a bool or a string array.
    private static void NormaliseCustomFieldValues(List<CustomFieldDto> fields)
    {
        foreach (var field in fields)
        {
            if (field.Value is not JsonElement element)
                continue;

            field.Value = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number when element.TryGetInt64(out var number) => number,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Array => element.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray(),
                _ => throw new InvalidOperationException(
                    $"A queued Contact us custom field has a value of kind {element.ValueKind}."),
            };
        }
    }
}
