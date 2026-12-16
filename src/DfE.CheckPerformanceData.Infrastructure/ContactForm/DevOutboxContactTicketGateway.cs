using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Infrastructure.ContactForm;

/// <summary>
/// The Contact us gateway when <c>Zendesk:UseFake</c> is true. It writes each ticket to the dev
/// outbox table (the same table as the worker's fake Zendesk service) and calls no Zendesk.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed class DevOutboxContactTicketGateway(IPortalDbContext dbContext) : IContactTicketGateway
{
    private const string OutboxReference = "contact-us";

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private static long _nextTicketId = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public Task<string> UploadAsync(string fileName, byte[] content, CancellationToken cancellationToken) =>
        Task.FromResult($"dev-upload-{Guid.NewGuid():N}");

    public async Task<long> CreateTicketAsync(
        CreateTicketRequestDto ticket, string idempotencyKey, CancellationToken cancellationToken)
    {
        var ticketId = Interlocked.Increment(ref _nextTicketId);

        dbContext.DevZendeskTickets.Add(new DevZendeskTicket
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UtcNow,
            ReferenceNumber = OutboxReference,
            Subject = ticket.Ticket.Subject,
            Priority = ticket.Ticket.Priority ?? string.Empty,
            Status = ticket.Ticket.Status ?? string.Empty,
            TicketId = ticketId,
            RawJson = JsonSerializer.Serialize(ticket, SerializerOptions),
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        return ticketId;
    }
}
