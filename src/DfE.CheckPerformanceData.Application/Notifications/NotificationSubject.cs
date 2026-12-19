namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The subject a send records. The template's subject is checked against
/// <see cref="EmailTemplateValidator.SubjectMaxLength"/> before its placeholders are filled, so a
/// long page title can make the rendered subject longer than the column. It is cut to fit rather
/// than failing the publish that queues the send.
/// </summary>
public static class NotificationSubject
{
    /// <summary>The length of <c>notification_sends.subject</c>.</summary>
    public const int MaxLength = EmailTemplateValidator.SubjectMaxLength;

    /// <summary>The subject, cut to <see cref="MaxLength"/> characters. Never ends in half of a
    /// surrogate pair.</summary>
    public static string Fit(string subject)
    {
        if (subject.Length <= MaxLength) return subject;

        var length = char.IsHighSurrogate(subject[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return subject[..length];
    }
}
