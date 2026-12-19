namespace DfE.CheckPerformanceData.Persistence.Entities;

// An email whose words an administrator owns, versioned and published exactly like a CMS page.
//
// GOV.UK Notify templates can only be authored in Notify's own web interface — the API exposes
// read and preview but no create or update — so "templates live in our admin" can only work one
// way: Notify holds one thin generic template carrying ((subject)) and ((body)) placeholders, and
// the real content lives here. Notify renders Markdown inside personalisation values, which is what
// makes that viable, and is also why anything interpolated into the body has to be escaped.
public sealed class EmailTemplate
{
    public Guid Id { get; set; }

    // Stable identifier the code uses to ask for a template, e.g. "page-changed". Never renamed:
    // the display Name is what an administrator edits.
    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    // What this template is sent for. Decides which placeholders are valid on it and which
    // sender (if any) can ever render it. Immutable once set: changing it would invalidate
    // placeholders already typed into the words.
    public string Trigger { get; set; } = Application.Notifications.EmailTemplateTriggers.PagePublished;

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    // Soft archive: an archived template drops out of the list, the pickers and the admin URLs, but the
    // row stays so its key is never reused and past sends can still name it.
    public DateTime? ArchivedAtUtc { get; set; }
    public string? ArchivedBy { get; set; }

    public ICollection<EmailTemplateVersion> Versions { get; set; } = [];
}
