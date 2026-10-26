using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Shared by every sender that writes to the email log, so they all describe the same failure in
// the same words and none of them can be broken by the log itself.
internal static class EmailLogRecording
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
            logger.LogWarning(ex, "Could not record a {TemplateKey} email in the email log.", record.TemplateKey);
        }
    }

    // What the log shows for a failed send. A rejected key gets a fixed sentence rather than the
    // SDK's text, which is about the key and has no business in a table administrators read.
    public static string FailureDetail(Exception ex) =>
        NotifyAuthExceptionUnwrapper.IsNotifyAuthException(ex) ? RejectedKeyDetail : ex.Message;

    public static IReadOnlyDictionary<string, object?> Snapshot(Dictionary<string, object> personalisation) =>
        personalisation.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
}
