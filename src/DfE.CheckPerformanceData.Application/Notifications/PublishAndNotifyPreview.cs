namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the confirmation page needs to describe the send it is about to authorise.</summary>
public sealed record PublishAndNotifyPreview
{
    public required Guid PageNodeId { get; init; }
    public required string PageTitle { get; init; }
    public required string PagePath { get; init; }

    /// <summary>The page version number that publishing now would make live. Null when the page has no version.</summary>
    public int? TargetVersion { get; init; }

    /// <summary>The minor version of <see cref="TargetVersion"/>. Each working-draft save changes it.</summary>
    public int? TargetMinorVersion { get; init; }

    /// <summary>How many people would be emailed. The figure the editor is asked to approve.</summary>
    public required int WatcherCount { get; init; }

    /// <summary>The subject line as it will actually be sent, placeholders filled.</summary>
    public string? Subject { get; init; }

    /// <summary>The rendered body, for the preview pane.</summary>
    public string? Body { get; init; }

    /// <summary>Null when no template has been published — the send cannot go ahead.</summary>
    public Guid? TemplateVersionId { get; init; }

    public string? TemplateName { get; init; }
    public int? TemplateVersion { get; init; }

    /// <summary>Null when no email rule covers this page — nobody can be notified about it.</summary>
    public string? RuleKey { get; init; }
    public string? RuleName { get; init; }

    /// <summary>
    /// The configured backstop on how many people a single send may reach without an explicit
    /// confirmation (<see cref="Application.Settings.SettingKeys.NotificationsMaxRecipientsPerSend"/>).
    /// Carried on the preview so the confirmation screen can warn before the send exists.
    /// </summary>
    public required int RecipientCeiling { get; init; }
}
