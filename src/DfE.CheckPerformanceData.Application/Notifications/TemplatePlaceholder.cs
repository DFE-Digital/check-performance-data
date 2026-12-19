namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a body or subject may refer to, and what it becomes. Validated at save time so a missing
/// or mistyped placeholder is caught by the person writing it, not by half an audience getting a
/// gap where a link should be.
/// </summary>
public sealed record TemplatePlaceholder(
    string Name,
    string Description,
    PlaceholderKind Kind,
    string SampleValue,
    bool RequiredToPublish = false)
{
    /// <summary>
    /// Shown when <see cref="RequiredToPublish"/> is true and the placeholder is missing from a
    /// draft an administrator is trying to publish. Null for every other placeholder.
    /// </summary>
    public string? RequiredMessage { get; init; }
}
