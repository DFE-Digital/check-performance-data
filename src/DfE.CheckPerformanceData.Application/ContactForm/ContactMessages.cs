namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>Where a stored Contact us message is on its way to a Zendesk ticket.</summary>
public enum ContactMessageStatus
{
    /// <summary>The portal stored the message and is sending it now.</summary>
    Sending,

    /// <summary>Zendesk has the ticket.</summary>
    Sent,

    /// <summary>Zendesk failed at submit time. The message waits on the contact queue.</summary>
    Queued,

    /// <summary>The worker could not send the message. It is on the dead-letter list.</summary>
    Failed,
}

/// <summary>One file of a stored Contact us message.</summary>
public sealed record ContactMessageAttachment(Guid Id, string FileName, long SizeBytes, string BlobName);

/// <summary>A Contact us message as the portal stores it.</summary>
public sealed class ContactMessageRecord
{
    public required Guid Id { get; init; }
    public required DateTime SubmittedAtUtc { get; init; }
    public string? QueryType { get; init; }
    public required string RequesterName { get; init; }
    public required string RequesterEmail { get; init; }
    public required string Subject { get; init; }
    public required bool WasSignedIn { get; init; }
    public ContactMessageStatus Status { get; init; }
    public long? ZendeskTicketId { get; init; }
    public DateTime? SentAtUtc { get; init; }
    public IReadOnlyList<ContactAnsweredQuestion> Questions { get; init; } = [];
    public IReadOnlyList<ContactMessageAttachment> Attachments { get; init; } = [];
}

/// <summary>One row of the admin list.</summary>
public sealed record ContactMessageRow(
    Guid Id,
    DateTime SubmittedAtUtc,
    string? QueryType,
    string RequesterName,
    string RequesterEmail,
    string Subject,
    ContactMessageStatus Status,
    long? ZendeskTicketId);

/// <summary>One page of the admin list. <see cref="Page"/> counts from 1.</summary>
public sealed record ContactMessagePage(IReadOnlyList<ContactMessageRow> Rows, int Page, int TotalCount);

/// <summary>Stores Contact us messages. Persistence implements it.</summary>
public interface IContactMessageStore
{
    Task AddAsync(ContactMessageRecord message, CancellationToken cancellationToken);

    Task MarkSentAsync(Guid id, long ticketId, DateTime sentAtUtc, CancellationToken cancellationToken);

    Task SetStatusAsync(Guid id, ContactMessageStatus status, CancellationToken cancellationToken);

    /// <summary>The newest messages first. A null filter value matches every message.</summary>
    Task<ContactMessagePage> ListAsync(
        string? queryType, ContactMessageStatus? status, int page, int pageSize, CancellationToken cancellationToken);

    Task<ContactMessageRecord?> GetAsync(Guid id, CancellationToken cancellationToken);
}
