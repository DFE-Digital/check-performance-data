using DfE.CheckPerformanceData.Application.Common;
using System.Globalization;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns a rendered template into a test send: a <c>[TEST] </c> subject prefix and a banner
/// identifying it as a test, who sent it and when — so nobody who receives one can mistake it for a
/// real send, and nobody reading a captured send can be unsure whether it went to a subscriber.
/// </summary>
public static class TestEmailComposer
{
    /// <summary>Shared with the test-send page's own subject preview, so the two never drift apart.</summary>
    public const string SubjectPrefix = "[TEST] ";

    private static readonly TimeZoneInfo London = UkTimeProvider.Zone;

    public static RenderedTemplate Compose(
        RenderedTemplate rendered, string senderName, DateTime sentAtUtc, string? serviceLabel,
        bool consoleFake = false)
    {
        var name = string.IsNullOrWhiteSpace(senderName)
            ? "an administrator"
            : NotifyMarkdownEscaper.Escape(senderName);

        var london = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(sentAtUtc, DateTimeKind.Utc), London);
        var time = london.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant();
        var date = london.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        var label = ServiceClause(serviceLabel, consoleFake);

        var banner =
            $"^ This is a test email sent from the Check Performance Data admin area by {name} " +
            $"at {time} on {date}{label}. It was not sent to any subscriber.";

        var body = $"{banner}\n\n---\n\n{rendered.Body}";

        return rendered with
        {
            Subject = $"{SubjectPrefix}{rendered.Subject}",
            Body = body
        };
    }

    /// <summary>
    /// The admin test-email form's body: the same identifying banner line as <see cref="Compose"/>,
    /// followed by the administrator's own typed text — escaped, so it arrives as plain text
    /// exactly as typed rather than being interpreted as GOV.UK Notify Markdown. Unlike
    /// <see cref="Compose"/> this has no rendered template underneath it, so there is no "It was
    /// not sent to any subscriber" line.
    /// </summary>
    public static string ComposePlain(
        string senderName, DateTime sentAtUtc, string body, string? serviceLabel = null, bool consoleFake = false)
    {
        var name = string.IsNullOrWhiteSpace(senderName)
            ? "an administrator"
            : NotifyMarkdownEscaper.Escape(senderName);

        var london = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(sentAtUtc, DateTimeKind.Utc), London);
        var time = london.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant();
        var date = london.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        var label = ServiceClause(serviceLabel, consoleFake);
        var banner = $"This is a test email sent from the Check Performance Data admin area by {name} at {time} on {date}{label}.";

        return $"{banner}\n\n{NotifyMarkdownEscaper.Escape(body)}";
    }

    // The service label, and the console fake wording when the email was not really sent. The
    // fake wording is the same text the admin status line shows.
    private static string ServiceClause(string? serviceLabel, bool consoleFake)
    {
        var clause = string.IsNullOrWhiteSpace(serviceLabel)
            ? string.Empty
            : $" through the {NotifyMarkdownEscaper.Escape(serviceLabel)} GOV.UK Notify service";

        return consoleFake
            ? $"{clause} ({NotifyMarkdownEscaper.Escape(Notify.NotifyFakeLabel.Text)})"
            : clause;
    }
}
