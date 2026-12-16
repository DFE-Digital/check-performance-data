namespace DfE.CheckPerformanceData.Persistence.Entities;

// A Contact us message, as the user sent it. The portal keeps it so an admin can read it and
// follow it to its Zendesk ticket. QuestionsJson and AttachmentsJson hold the answered
// questions (label and readable answer) and the file names and blob names. They hold personal
// data, so the automatic audit does not copy this row (see PortalDbContext).
public sealed class ContactMessage
{
    public Guid Id { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public string? QueryType { get; set; }
    public string RequesterName { get; set; } = string.Empty;
    public string RequesterEmail { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public bool WasSignedIn { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? ZendeskTicketId { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public string QuestionsJson { get; set; } = "[]";
    public string AttachmentsJson { get; set; } = "[]";
}
