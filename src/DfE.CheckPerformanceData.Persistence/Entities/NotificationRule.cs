namespace DfE.CheckPerformanceData.Persistence.Entities;

// Whether publishing a page should offer to notify anyone, and with which words, as a row rather
// than a branch. Scoping notifications to a section of the site, or switching them off during an
// incident, becomes an audited admin action instead of a deployment.
public sealed class NotificationRule
{
    public Guid Id { get; set; }

    // Stable id derived from Name at create time and never changed afterwards. Copied onto every
    // NotificationSend it produces, so the send history survives the rule being edited or deleted.
    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    // What this rule reacts to. Stored as a string, not a hard-coded branch, so a later trigger is
    // a code change rather than a migration.
    public string Trigger { get; set; } = string.Empty;

    // "" covers every page; otherwise a page path such as "guidance" or "guidance/ks4", matched on
    // whole segments. Never null — see NotificationRuleConfiguration for why.
    public string ScopePathPrefix { get; set; } = string.Empty;

    // List joined rules only: the Key of one mailing list, or "" for every list. Never null, for the
    // same reason as ScopePathPrefix. FK-by-key because MailingList.Key never changes.
    public string ScopeListKey { get; set; } = string.Empty;

    // FK-by-key to EmailTemplate.Key rather than a foreign key column: the template a rule points
    // at can be missing or unpublished without breaking the rule row itself.
    public string EmailTemplateKey { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}
