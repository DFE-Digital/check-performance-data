using System.Text.Json;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Shared by every sender that writes to the email log, so they all describe the same failure in
// the same words and none of them can be broken by the log itself.
internal static partial class EmailLogRecording
{
    public const string RejectedKeyDetail = "GOV.UK Notify rejected the API key.";

    // IEmailLog promises never to throw; this guards the send anyway, because an email that went
    // must never be reported as failed (or retried) just because its log row could not be written.
    // Always CancellationToken.None: an email that was attempted is recorded even if the caller
    // has since given up waiting.
    public static async Task TryRecordAsync(this IEmailLog log, EmailLogRecord record, ILogger logger)
    {
        try
        {
            await log.RecordAsync(record, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not record a {TemplateKey} email in the email log. {ExceptionType}: {Error}",
                record.TemplateKey, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    // What the log shows for a failed send. A rejected key gets a fixed sentence rather than the
    // SDK's text, which is about the key and has no business in a table administrators read. Any
    // other text has addresses masked, because an exception message can name the recipient.
    public static string FailureDetail(Exception ex) =>
        NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex)
            ? RejectedKeyDetail
            : SendErrorText.Redact(DescribeNotifyError(ex.Message), int.MaxValue) ?? ex.GetType().Name;

    // Notify's client reports a refused send as "Status code 400. Error: {json} , Exception: ..."
    // with the errors repeated after the JSON. The two refusals an administrator can fix themselves
    // get a sentence saying how; any other gets Notify's own messages, once each. Text that is not
    // in that shape is kept as it is.
    public static string DescribeNotifyError(string message)
    {
        if (message.Contains("team-only API key", StringComparison.OrdinalIgnoreCase))
        {
            return "GOV.UK Notify will not send to this address with a team-only API key. "
                + "Use a live API key, or add the address to the guest list in GOV.UK Notify.";
        }

        if (message.Contains("trial mode", StringComparison.OrdinalIgnoreCase))
        {
            return "GOV.UK Notify will not send to this address while the service is in trial mode. "
                + "Add the address to the guest list in GOV.UK Notify.";
        }

        var status = StatusCode().Match(message);
        var start = message.IndexOf('{');
        var end = message.IndexOf("} , Exception", StringComparison.Ordinal);
        if (!status.Success || start < 0 || end < start)
        {
            return message;
        }

        try
        {
            using var json = JsonDocument.Parse(message[start..(end + 1)]);
            var errors = json.RootElement.GetProperty("errors").EnumerateArray()
                .Select(e => e.TryGetProperty("message", out var m) ? m.GetString() : null)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m!.TrimEnd('.') + ".")
                .ToList();
            return errors.Count == 0
                ? message
                : $"GOV.UK Notify refused the email (status {status.Groups[1].Value}): {string.Join(" ", errors)}";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return message;
        }
    }

    /// <summary>
    /// The HTTP status code at the start of a GOV.UK Notify client error ("Status code 400. ..."),
    /// or null when the message does not start with one. The SDK has no status property, so this
    /// anchored match is the one place that reads it. Digits elsewhere in the text never count.
    /// </summary>
    public static int? StatusCodeOf(string? message) =>
        message is not null && StatusCode().Match(message) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"^Status code (\d{3})")]
    private static partial Regex StatusCode();

    public static IReadOnlyDictionary<string, object?> Snapshot(Dictionary<string, object> personalisation) =>
        personalisation.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
}
