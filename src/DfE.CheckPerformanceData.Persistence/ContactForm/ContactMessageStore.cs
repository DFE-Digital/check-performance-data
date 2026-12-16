using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.ContactForm;

/// <summary>Stores Contact us messages in the <c>contact_messages</c> table.</summary>
public sealed class ContactMessageStore(IPortalDbContext dbContext) : IContactMessageStore
{
    public async Task AddAsync(ContactMessageRecord message, CancellationToken cancellationToken)
    {
        dbContext.ContactMessages.Add(new ContactMessage
        {
            Id = message.Id,
            SubmittedAtUtc = message.SubmittedAtUtc,
            QueryType = message.QueryType,
            RequesterName = message.RequesterName,
            RequesterEmail = message.RequesterEmail,
            Subject = message.Subject,
            WasSignedIn = message.WasSignedIn,
            Status = message.Status.ToString(),
            ZendeskTicketId = message.ZendeskTicketId,
            SentAtUtc = message.SentAtUtc,
            QuestionsJson = JsonSerializer.Serialize(message.Questions),
            AttachmentsJson = JsonSerializer.Serialize(message.Attachments),
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkSentAsync(Guid id, long ticketId, DateTime sentAtUtc, CancellationToken cancellationToken)
    {
        var sent = ContactMessageStatus.Sent.ToString();
        await dbContext.ContactMessages
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Status, sent)
                .SetProperty(m => m.ZendeskTicketId, ticketId)
                .SetProperty(m => m.SentAtUtc, sentAtUtc), cancellationToken);
    }

    public async Task SetStatusAsync(Guid id, ContactMessageStatus status, CancellationToken cancellationToken)
    {
        var value = status.ToString();
        var sent = ContactMessageStatus.Sent.ToString();
        // A sent message stays sent: a late status from a slower path must not hide its ticket.
        await dbContext.ContactMessages
            .Where(m => m.Id == id && m.Status != sent)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, value), cancellationToken);
    }

    public async Task<ContactMessagePage> ListAsync(
        string? queryType, ContactMessageStatus? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = dbContext.ContactMessages.AsNoTracking();
        if (queryType is not null)
            query = query.Where(m => m.QueryType == queryType);
        if (status is { } s)
        {
            var value = s.ToString();
            query = query.Where(m => m.Status == value);
        }

        var total = await query.CountAsync(cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, lastPage);

        var rows = await query
            .OrderByDescending(m => m.SubmittedAtUtc)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new { m.Id, m.SubmittedAtUtc, m.QueryType, m.RequesterName, m.RequesterEmail, m.Subject, m.Status, m.ZendeskTicketId })
            .ToListAsync(cancellationToken);

        return new ContactMessagePage(
            [.. rows.Select(r => new ContactMessageRow(
                r.Id, r.SubmittedAtUtc, r.QueryType, r.RequesterName, r.RequesterEmail, r.Subject,
                ParseStatus(r.Status), r.ZendeskTicketId))],
            page,
            total);
    }

    public async Task<ContactMessageRecord?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var m = await dbContext.ContactMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (m is null)
            return null;

        return new ContactMessageRecord
        {
            Id = m.Id,
            SubmittedAtUtc = m.SubmittedAtUtc,
            QueryType = m.QueryType,
            RequesterName = m.RequesterName,
            RequesterEmail = m.RequesterEmail,
            Subject = m.Subject,
            WasSignedIn = m.WasSignedIn,
            Status = ParseStatus(m.Status),
            ZendeskTicketId = m.ZendeskTicketId,
            SentAtUtc = m.SentAtUtc,
            Questions = JsonSerializer.Deserialize<List<ContactAnsweredQuestion>>(m.QuestionsJson) ?? [],
            Attachments = JsonSerializer.Deserialize<List<ContactMessageAttachment>>(m.AttachmentsJson) ?? [],
        };
    }

    // Fail closed: a status that this code does not know throws, so a bad row is seen at once.
    private static ContactMessageStatus ParseStatus(string value) =>
        Enum.Parse<ContactMessageStatus>(value);
}
