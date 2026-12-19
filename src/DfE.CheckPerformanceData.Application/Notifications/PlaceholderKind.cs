namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a placeholder's value is allowed to contain. <see cref="Text"/> is escaped before it is
/// interpolated — the value came from a content editor, not from whoever wrote the template — and
/// <see cref="Url"/> is checked against the configured link base instead, because escaping a URL
/// would break it.
/// </summary>
public enum PlaceholderKind
{
    Text,
    Url,

    /// <summary>
    /// A block of Markdown the service builds itself (a digest list). Inserted as it is: the service
    /// escapes every title and checks every link while it builds the block. Not allowed in a subject.
    /// </summary>
    Markdown
}
