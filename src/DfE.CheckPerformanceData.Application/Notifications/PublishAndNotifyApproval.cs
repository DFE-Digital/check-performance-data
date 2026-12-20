namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What the editor saw and approved on the confirmation screen. Each value is checked again when
/// the editor confirms. A value that changed refuses the send.
/// </summary>
/// <param name="Count">The number of people the screen showed.</param>
/// <param name="RuleKey">The key of the email rule the screen showed.</param>
/// <param name="TemplateVersionId">The template version the screen rendered.</param>
/// <param name="TargetVersion">The page version the screen named. Null when it named none.</param>
/// <param name="OverrideCeiling">True when the editor confirmed a send above the ceiling.</param>
/// <param name="TargetMinorVersion">The minor version of that page version. A working-draft save
/// changes it, so a changed value means changed words. Null when the screen named no version.</param>
/// <param name="ApprovedBy">The sign-in id of the admin who approved the send. The send records it,
/// as a cancel or a retry of the send does. Null records the page editor's name instead.</param>
public sealed record PublishAndNotifyApproval(
    int Count, string? RuleKey, Guid? TemplateVersionId, int? TargetVersion, bool OverrideCeiling = false,
    int? TargetMinorVersion = null, string? ApprovedBy = null);
