using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>One email that the console fake was given, as the development capture keeps it.</summary>
public sealed record DevCapturedEmail(
    DateTime CapturedAtUtc,
    string TemplateId,
    string? ClientReference,
    IReadOnlyDictionary<string, string?> Personalisation,
    string? OneClickUnsubscribeUrl);
