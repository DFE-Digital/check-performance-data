namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>One email that the console fake was given, as the development capture keeps it.</summary>
public sealed record DevCapturedEmail(
    DateTime CapturedAtUtc,
    string TemplateId,
    string? ClientReference,
    IReadOnlyDictionary<string, string?> Personalisation,
    string? OneClickUnsubscribeUrl);
