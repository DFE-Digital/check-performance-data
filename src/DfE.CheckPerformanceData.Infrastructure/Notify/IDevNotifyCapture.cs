using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Keeps the last emails the console fake was given for each address, with their real links, so
/// an end-to-end test can follow them. The email log masks every token, so it cannot do this.
/// </summary>
public interface IDevNotifyCapture
{
    bool IsEnabled { get; }

    Task RecordAsync(
        string email,
        string templateId,
        IReadOnlyDictionary<string, object>? personalisation,
        string? clientReference,
        string? oneClickUnsubscribeUrl,
        CancellationToken cancellationToken);

    /// <summary>The kept emails for the address, newest first.</summary>
    Task<IReadOnlyList<DevCapturedEmail>> ReadAsync(string email, CancellationToken cancellationToken);
}
