namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The email template CMS: draft, preview, publish, and render.
///
/// The publish model mirrors the page tree deliberately — work on a draft quietly, send tests from
/// it, and whatever was last published is what actually gets sent. That is the behaviour
/// administrators already understand from editing pages, and it is the property that makes it safe
/// to experiment with wording on a template that is live.
/// </summary>
public interface IEmailTemplateService
{
    Task<IReadOnlyList<EmailTemplateSummary>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>One page of the admin list: active templates, archived ones, or both, by name and then
    /// id. A page out of range shows the nearest page. <see cref="GetAllAsync"/> stays active-only
    /// so pickers and lookups never offer an archived template.</summary>
    Task<AdminListPage<EmailTemplateSummary>> GetListAsync(
        TemplateListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default);

    Task<EmailTemplateSummary?> GetByKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Read-only: the draft (if any) and the published version, without creating a draft.</summary>
    Task<EmailTemplateDetail?> GetDetailAsync(Guid templateId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmailTemplateVersionDto>> GetVersionsAsync(
        Guid templateId, CancellationToken cancellationToken = default);

    Task<EmailTemplateVersionDto?> GetVersionAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default);

    /// <summary>One page of the template's versions, newest first. The live version and the draft
    /// are worked out over every version, so a row shows the same state on each page. A page out of
    /// range shows the nearest page.</summary>
    Task<EmailTemplateVersionPage> GetVersionPageAsync(
        Guid templateId, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// The version an administrator is working on: the highest one if it is unpublished, otherwise
    /// a fresh copy of the published one. Never returns the published version itself for editing,
    /// so a keystroke cannot change what is being sent right now.
    /// </summary>
    Task<EmailTemplateVersionDto?> GetOrCreateDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default);

    Task SaveDraftAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the current draft and, if it passes, gives it a publish window starting now with no
    /// end — "publish now". Refuses to publish an invalid draft even if a caller skipped the
    /// form-level check. Idempotent: nothing to publish is not an error.
    /// </summary>
    /// <summary>
    /// Saves the posted words into the draft and publishes exactly that revision. Returns Invalid,
    /// with an error, when another editor saved or published the draft between the save and the
    /// publish, so words the editor did not check are never published.
    /// </summary>
    Task<TemplatePublishOutcome> SaveAndPublishAsync(
        Guid templateId, string subject, string body, string? userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="SaveAndPublishAsync(Guid, string, string, string?, CancellationToken)"/>, but the
    /// save is refused (Invalid, with an error) when the draft is no longer at
    /// <paramref name="expectedRevision"/>, the revision the edit page showed. Null skips that check.
    /// </summary>
    Task<TemplatePublishOutcome> SaveAndPublishAsync(
        Guid templateId, string subject, string body, string? userId, TemplateRevision? expectedRevision,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the posted words into the draft, only when the draft is still at
    /// <paramref name="expectedRevision"/>, the revision the edit page showed. Returns Stale, and
    /// saves nothing, when another editor saved since. Two plain saves are then not last writer
    /// wins. When the page showed the live version (no draft yet), a draft this call has to start
    /// counts as current, but one another editor started and saved into does not. Null skips the
    /// check.
    /// </summary>
    Task<TemplateSaveStatus> SaveDraftAtRevisionAsync(
        Guid templateId, string subject, string body, string? userId, TemplateRevision? expectedRevision,
        CancellationToken cancellationToken = default);

    Task<TemplatePublishOutcome> PublishDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives a version a publish window: <paramref name="fromUtc"/> null means "start now". Validates
    /// the version's words every time, not only on first publish, because validation rules can have
    /// changed since an old version was written. When <paramref name="expectedMinorVersion"/> is given
    /// and the version's words have been saved since, nothing is changed and the outcome is Invalid
    /// with <see cref="TemplateRevisionMessages.ChangedWhilePublishing"/>.
    /// </summary>
    Task<TemplateScheduleOutcome> ScheduleVersionAsync(
        Guid templateId, int versionId, DateTime? fromUtc, DateTime? toUtc, string? userId,
        CancellationToken cancellationToken = default, int? expectedMinorVersion = null);

    /// <summary>Clears a scheduled version's dates. Refused unless its start is still in the future —
    /// nothing has ever been sent from it, so turning it back into an undated version is safe.</summary>
    Task<TemplateScheduleOutcome> CancelScheduleAsync(
        Guid templateId, int versionId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Reports whether a version could be deleted, without changing anything. Used by the
    /// confirm page's GET.</summary>
    Task<TemplateVersionDeleteOutcome> CheckDeleteAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default);

    /// <summary>Soft-deletes a version: live, scheduled, and send-referenced versions are refused.</summary>
    Task<TemplateVersionDeleteOutcome> DeleteVersionAsync(
        Guid templateId, int versionId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Reports whether a whole template could be archived, and if not why, without changing
    /// anything. Allowed only when nothing can still pick the template to send.</summary>
    Task<TemplateArchiveOutcome> CheckTemplateArchiveAsync(
        Guid templateId, CancellationToken cancellationToken = default);

    /// <summary>Archives a whole template after re-running the same check. The key stays
    /// reserved and the versions are kept, so past sends still name it.</summary>
    Task<TemplateArchiveOutcome> ArchiveTemplateAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Makes an archived template active again. The versions are left as they were. A
    /// template that is already active is a no-op.</summary>
    Task<TemplateRestoreOutcome> RestoreTemplateAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default);

    /// <summary>One page of what happened to the template as a whole, newest first. Works for
    /// archived templates. A page out of range shows the nearest page.</summary>
    Task<AdminListPage<EmailTemplateHistoryEntry>> GetHistoryPageAsync(
        Guid templateId, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>How many versions of this template are deleted and so hidden from the history —
    /// shown as a line under the table so the gap in the numbering is explained.</summary>
    Task<int> GetDeletedVersionCountAsync(Guid templateId, CancellationToken cancellationToken = default);

    /// <summary>Creates a new, empty template for the given trigger. Returns its id.</summary>
    Task<Guid> CreateAsync(
        string name, string? description, string trigger, string? userId,
        CancellationToken cancellationToken = default);

    /// <summary>The service's clock, so a page that shows a version's status uses the same instant
    /// the service decides with.</summary>
    DateTime GetNowUtc();

    /// <summary>Works out the schedule page's extras for a version. <paramref name="proposedEndUtc"/>
    /// is the end being considered for a live version, or null. When it is set, the warning says
    /// whether ending the version then leaves nothing in use (resolved with the public resolver
    /// over this template's windows).</summary>
    Task<TemplateScheduleContext> GetScheduleContextAsync(
        Guid templateId, EmailTemplateVersionDto version, DateTime? proposedEndUtc,
        CancellationToken cancellationToken = default);

    /// <summary>The errors in a template name and description, in form-field terms. Create and a
    /// details change throw for the same input, so a form checks here first.</summary>
    IReadOnlyList<TemplateValidationError> ValidateDetails(string? name, string? description);

    /// <summary>Renames or re-describes a template. Key and trigger are immutable.</summary>
    Task<bool> UpdateDetailsAsync(
        Guid templateId, string name, string? description, string? userId,
        uint? expectedVersion = null, CancellationToken cancellationToken = default);

    /// <summary>The row version of a template. Pass it back to <see cref="UpdateDetailsAsync"/> so a save refuses when the template changed since the form loaded. Zero when it does not exist.</summary>
    Task<uint> GetRowVersionAsync(Guid templateId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts an unpublished draft for each system template this environment is missing. Never
    /// touches a row that already exists. Returns how many were created.
    /// </summary>
    Task<int> EnsureSystemTemplatesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders the published version for one recipient. Null when the template is unknown or has
    /// never been published — a caller must treat that as "do not send", not as an empty email.
    /// </summary>
    Task<RenderedTemplate?> RenderPublishedAsync(
        string key, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default);

    /// <summary>Renders a specific version, for the preview pane and for test sends from a draft.</summary>
    Task<RenderedTemplate?> RenderVersionAsync(
        Guid templateId, int versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders one version by its own id. What the outbox uses: a send records the version it was
    /// authorised against, so a reword part-way through a fan-out cannot give half the audience
    /// different words. Null when the version no longer exists.
    /// </summary>
    Task<RenderedTemplate?> RenderVersionByIdAsync(
        Guid versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default);
}
