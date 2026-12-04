namespace DfE.CheckPerformanceData.Persistence.Entities;

// One thing that happened to an email template as a whole, shown to administrators as the
// template's history: it was created, renamed, re-described, had a version published, scheduled,
// unscheduled or deleted, or was archived or restored. Draft saves are deliberately not recorded —
// the version list already shows those. Written in the same transaction as the change it describes.
//
// Action holds one of the EmailTemplateEventActions codes; Detail is the plain-text part that
// completes the sentence (a version number, or "from 'A' to 'B'").
public sealed class EmailTemplateEvent
{
    public Guid Id { get; set; }
    public Guid EmailTemplateId { get; set; }
    public EmailTemplate EmailTemplate { get; set; } = null!;
    public DateTime OccurredAtUtc { get; set; }
    public string? Actor { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Detail { get; set; }
}
