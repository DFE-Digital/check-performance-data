using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

public sealed class DevConsoleNotifyService : INotifyService
{
    private readonly ILogger<DevConsoleNotifyService> _logger;

    public DevConsoleNotifyService(ILogger<DevConsoleNotifyService> logger)
    {
        _logger = logger;
    }

    public Task SendNotificationsAsync(
        string referenceNumber,
        string deadline,
        IReadOnlyCollection<string> recipientEmails,
        NotificationType notificationType,
        EmailSubstitutions substitutions,
        string? url = null,
        IReadOnlyCollection<BulkSubmissionReference>? references = null)
    {
        var recipientCount = recipientEmails.Count;
        var recipientList = string.Join(", ", recipientEmails);
        // Reference numbers only: the records carry pupil names, and a name never reaches a
        // log line. The repo rule in AGENTS.md forbids logging personal data.
        var refs = references is { Count: > 0 }
            ? string.Join(", ", references.Select(r => r.ReferenceNumber))
            : referenceNumber;

        _logger.LogInformation(
            "[Notify:Fake] Sending {NotificationType} notification\n  Reference(s): {References}\n  Deadline: {Deadline}\n  Recipients: {RecipientCount} — [{RecipientEmails}]{Url}\n  CeName: {CeName}\n  LearnerNoun: {LearnerNoun}\n  TurnaroundCommitment: {TurnaroundCommitment}",
            notificationType, refs, deadline, recipientCount, recipientList,
            string.IsNullOrEmpty(url) ? "" : $"\n  URL: {url}",
            substitutions.CeName, substitutions.LearnerNoun, substitutions.TurnaroundCommitment);

        return Task.CompletedTask;
    }

    public Task<bool> SendDlqThresholdEmailAsync(string toEmail, int dlqDepth, int threshold)
    {
        _logger.LogInformation(
            "[Notify:Fake] DLQ Threshold Alert\n  To: {ToEmail}\n  DLQ Depth: {DlqDepth}\n  Threshold: {Threshold}",
            toEmail, dlqDepth, threshold);

        return Task.FromResult(true);
    }
}
