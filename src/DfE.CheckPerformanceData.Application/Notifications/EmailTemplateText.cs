namespace DfE.CheckPerformanceData.Application.Notifications;

public static class EmailTemplateText
{
    /// <summary>
    /// Whether a posted subject and body are the same words as the published version. Used to skip
    /// creating a draft that would only copy what is live. Line endings are normalised first,
    /// because a textarea can round-trip "\n" as "\r\n" with no real change.
    /// </summary>
    public static bool IsUnchanged(EmailTemplateVersionDto? published, string? subject, string? body) =>
        published is not null
        && NormaliseLineEndings(subject) == NormaliseLineEndings(published.Subject)
        && NormaliseLineEndings(body) == NormaliseLineEndings(published.Body);

    private static string NormaliseLineEndings(string? s) => (s ?? string.Empty).Replace("\r\n", "\n");
}
