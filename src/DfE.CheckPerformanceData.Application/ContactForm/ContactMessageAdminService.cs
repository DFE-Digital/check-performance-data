using System.Globalization;
using System.Text.Json;
using DfE.CheckPerformanceData.Application.ZendeskClient;

namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>One row of the admin list, ready to show.</summary>
public sealed record ContactMessageListItem(
    Guid Id,
    DateTime SubmittedAtUtc,
    string QueryTypeLabel,
    string RequesterName,
    string RequesterEmail,
    string Subject,
    ContactMessageStatus Status,
    long? ZendeskTicketId,
    string? ZendeskTicketUrl);

/// <summary>A query type that the admin list can filter on.</summary>
public sealed record ContactQueryTypeOption(string Value, string Label);

public sealed class ContactMessageList
{
    public IReadOnlyList<ContactMessageListItem> Rows { get; init; } = [];
    public IReadOnlyList<ContactQueryTypeOption> QueryTypes { get; init; } = [];
    public string? SelectedQueryType { get; init; }
    public ContactMessageStatus? SelectedStatus { get; init; }

    /// <summary>The current page, from 1.</summary>
    public int Page { get; init; }

    public int TotalPages { get; init; }
    public int TotalCount { get; init; }
}

public sealed class ContactMessageDetails
{
    public required ContactMessageRecord Message { get; init; }
    public required string QueryTypeLabel { get; init; }
    public string? ZendeskTicketUrl { get; init; }
}

/// <summary>A downloaded file of a message.</summary>
public sealed record ContactMessageFile(string FileName, byte[] Content);

public interface IContactMessageAdminService
{
    Task<ContactMessageList> ListAsync(
        string? queryType, ContactMessageStatus? status, int page, CancellationToken cancellationToken);

    Task<ContactMessageDetails?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The stored message as indented JSON, or null when there is no such message.</summary>
    Task<string?> GetJsonAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>One file of a message, or null when the message or the file does not exist.</summary>
    Task<ContactMessageFile?> GetAttachmentAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken);
}

/// <summary>Reads the stored Contact us messages for the admin pages.</summary>
public sealed class ContactMessageAdminService(
    IContactMessageStore store,
    IContactAttachmentStore attachments,
    IContactFormDefinitionSource definitionSource,
    IZendeskTicketLinks ticketLinks) : IContactMessageAdminService
{
    public const int PageSize = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public async Task<ContactMessageList> ListAsync(
        string? queryType, ContactMessageStatus? status, int page, CancellationToken cancellationToken)
    {
        var queryTypes = QueryTypes();
        // A query type that the form does not offer matches nothing useful: treat it as no filter.
        var filter = queryTypes.Any(q => q.Value == queryType) ? queryType : null;
        page = Math.Max(1, page);

        var result = await store.ListAsync(filter, status, page, PageSize, cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)PageSize));

        return new ContactMessageList
        {
            Rows = [.. result.Rows.Select(r => new ContactMessageListItem(
                r.Id, r.SubmittedAtUtc, LabelFor(queryTypes, r.QueryType), r.RequesterName, r.RequesterEmail,
                r.Subject, r.Status, r.ZendeskTicketId, TicketUrl(r.ZendeskTicketId)))],
            QueryTypes = queryTypes,
            SelectedQueryType = filter,
            SelectedStatus = status,
            Page = result.Page,
            TotalPages = totalPages,
            TotalCount = result.TotalCount,
        };
    }

    public async Task<ContactMessageDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var message = await store.GetAsync(id, cancellationToken);
        if (message is null)
            return null;

        return new ContactMessageDetails
        {
            Message = message,
            QueryTypeLabel = LabelFor(QueryTypes(), message.QueryType),
            ZendeskTicketUrl = TicketUrl(message.ZendeskTicketId),
        };
    }

    public async Task<string?> GetJsonAsync(Guid id, CancellationToken cancellationToken)
    {
        var message = await store.GetAsync(id, cancellationToken);
        if (message is null)
            return null;

        // The blob names are storage detail. The download names each file only.
        return JsonSerializer.Serialize(new
        {
            message.Id,
            message.SubmittedAtUtc,
            message.QueryType,
            message.RequesterName,
            message.RequesterEmail,
            message.Subject,
            message.WasSignedIn,
            message.Status,
            message.ZendeskTicketId,
            message.SentAtUtc,
            message.Questions,
            Attachments = message.Attachments.Select(a => new { a.FileName, a.SizeBytes }),
        }, JsonOptions);
    }

    public async Task<ContactMessageFile?> GetAttachmentAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken)
    {
        var message = await store.GetAsync(id, cancellationToken);
        var attachment = message?.Attachments.FirstOrDefault(a => a.Id == attachmentId);
        if (attachment is null)
            return null;

        var content = await attachments.GetAsync(attachment.BlobName, cancellationToken);
        return content is null ? null : new ContactMessageFile(attachment.FileName, content);
    }

    private string? TicketUrl(long? ticketId) =>
        ticketId is { } id ? ticketLinks.TicketUrl(id.ToString(CultureInfo.InvariantCulture)) : null;

    private IReadOnlyList<ContactQueryTypeOption> QueryTypes() =>
        definitionSource.Get().Fields
            .FirstOrDefault(f => f.Role == ContactFieldRole.QueryType)?.Options
            .Where(o => o.IsAvailable)
            .Select(o => new ContactQueryTypeOption(o.Value, o.Label))
            .ToList() ?? [];

    private static string LabelFor(IReadOnlyList<ContactQueryTypeOption> queryTypes, string? value) =>
        queryTypes.FirstOrDefault(q => q.Value == value)?.Label ?? value ?? "Not recorded";
}
