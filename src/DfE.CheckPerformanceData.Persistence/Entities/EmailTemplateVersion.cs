namespace DfE.CheckPerformanceData.Persistence.Entities;

// One snapshot of a template's words. Dated like a CMS page version: live while now is inside its
// publish window, latest start wins on an overlap, and a version with no start is a draft. A send
// records the version it rendered, so changing a version's dates later never changes the words an
// email already in flight is sending. Deleted versions keep their row (and their number) and are
// hidden from the admin area and from resolution.
public sealed class EmailTemplateVersion
{
    public Guid Id { get; set; }

    public Guid EmailTemplateId { get; set; }
    public EmailTemplate EmailTemplate { get; set; } = null!;

    public int VersionId { get; set; }

    // Null means this version has never been given dates — a draft. Otherwise the version is live
    // while PublishFromUtc <= now and (PublishToUtc is null or PublishToUtc > now); see
    // EmailTemplateLiveVersions, which uses the same resolver as CMS pages.
    public DateTime? PublishFromUtc { get; set; }
    public DateTime? PublishToUtc { get; set; }

    public string Subject { get; set; } = string.Empty;

    // GOV.UK Notify's Markdown subset. Authored here, passed to Notify as the ((body))
    // personalisation value, and rendered by Notify — never by us, so that what an administrator
    // previews is produced by the same renderer that will produce the real thing.
    public string Body { get; set; } = string.Empty;

    // Counts saves since this version was created, or since its dates were last set (which resets it
    // to zero).
    public int MinorVersion { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }

    // Who last saved a draft, and when — distinct from CreatedBy, which is whoever started this
    // version and must not be overwritten by a later editor.
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }

    // When and by whom this version's dates were last set — not necessarily "made live", since a
    // version can be scheduled for the future or given dates in the past.
    public DateTime? PublishedAtUtc { get; set; }
    public string? PublishedBy { get; set; }

    // Set once an administrator deletes the version. The row and its number are kept: test-send
    // history joins on this id, and a send may still point at it, so it can never disappear outright.
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }
}
