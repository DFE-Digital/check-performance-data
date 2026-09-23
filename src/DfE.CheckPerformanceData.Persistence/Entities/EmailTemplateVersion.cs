namespace DfE.CheckPerformanceData.Persistence.Entities;

// One snapshot of a template's words. Deliberately isomorphic to PageNodeVersion so the admin
// experience is the one editors already know: work on a draft quietly, send tests from it, and
// whatever was last published is what actually gets sent.
//
// The simplification against PageNodeVersion is that there is no publish window. A page can be
// scheduled; an email template is either the live one or it is not, and a scheduled template would
// mean a send picking up different words depending on the minute it drained from the outbox.
public sealed class EmailTemplateVersion
{
    public Guid Id { get; set; }

    public Guid EmailTemplateId { get; set; }
    public EmailTemplate EmailTemplate { get; set; } = null!;

    public int VersionId { get; set; }

    // Exactly one version per template may carry this. It is the one every send renders.
    public bool IsPublished { get; set; }

    public string Subject { get; set; } = string.Empty;

    // GOV.UK Notify's Markdown subset. Authored here, passed to Notify as the ((body))
    // personalisation value, and rendered by Notify — never by us, so that what an administrator
    // previews is produced by the same renderer that will produce the real thing.
    public string Body { get; set; } = string.Empty;

    // Counts saves since this version was created (or since it was last published, which resets it
    // to zero). Doubles as the preview cache's discriminator, so a just-saved draft never shows a
    // stale preview for up to a minute.
    public int MinorVersion { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }

    // Who last saved a draft, and when — distinct from CreatedBy, which is whoever started this
    // version and must not be overwritten by a later editor.
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    public DateTime? PublishedAtUtc { get; set; }
    public string? PublishedBy { get; set; }
}
