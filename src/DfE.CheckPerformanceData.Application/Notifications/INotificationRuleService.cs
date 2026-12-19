namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides which pages offer "publish and notify", and with which template. Rules are read here for
/// both the admin screens and the publish path itself — one small table, one class, rather than a
/// separate resolver interface for what is fundamentally the same data.
/// </summary>
public interface INotificationRuleService
{
    Task<IReadOnlyList<NotificationRuleView>> GetAllAsync(CancellationToken ct = default);

    /// <summary>One page of the rules index, by scope, then name, then id. A page out of range shows
    /// the nearest page.</summary>
    Task<AdminListPage<NotificationRuleView>> GetPageAsync(int page, int pageSize, CancellationToken ct = default);

    Task<NotificationRuleView?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>The templates a rule form offers (see <see cref="NotificationRuleChoices.Templates"/>).</summary>
    Task<RuleTemplateChoices> GetTemplateChoicesAsync(
        string? currentKey, string? trigger, CancellationToken ct = default);

    /// <summary>The lists a rule form offers. Reads names only, not member counts.</summary>
    Task<IReadOnlyList<RuleListChoice>> GetListChoicesAsync(string? storedKey, CancellationToken ct = default);

    Task<NotificationRuleSaveResult> CreateAsync(
        NotificationRuleInput input, string? userId, CancellationToken ct = default);

    /// <param name="expectedVersion">The <see cref="NotificationRuleView.Version"/> the form loaded. When the
    /// rule changed since, the save throws <see cref="ConcurrencyConflictException"/>. Null skips the check.</param>
    Task<NotificationRuleSaveResult> UpdateAsync(
        Guid id, NotificationRuleInput input, string? userId, uint? expectedVersion = null,
        CancellationToken ct = default);

    /// <summary>
    /// Turning a rule off always succeeds. Turning it on re-runs the scope-conflict check and
    /// returns the same error a save would; a broken template does not block turning on, it shows
    /// red instead. A null <see cref="NotificationRuleSaveResult.Id"/> with no errors means not found.
    /// </summary>
    Task<NotificationRuleSaveResult> SetEnabledAsync(
        Guid id, bool enabled, string? userId, uint? expectedVersion = null, CancellationToken ct = default);

    Task<bool> DeleteAsync(Guid id, uint? expectedVersion = null, CancellationToken ct = default);

    /// <summary>
    /// The most specific enabled rule whose template exists, is published, and matches the
    /// trigger, that covers <paramref name="pagePath"/>. Null when nothing does.
    /// </summary>
    Task<ResolvedNotificationRule?> ResolveForPagePublishAsync(
        string pagePath, CancellationToken ct = default);

    /// <summary>
    /// The enabled List joined rule that covers <paramref name="listKey"/>, whose template exists,
    /// is published and matches the trigger. A rule for that one list beats the every-list rule.
    /// Null when nothing applies.
    /// </summary>
    Task<ResolvedNotificationRule?> ResolveForListJoinAsync(
        string listKey, CancellationToken ct = default);
}
