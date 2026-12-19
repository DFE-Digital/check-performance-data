namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// What GOV.UK Notify's own preview renderer returned for a template and personalisation.
/// </summary>
/// <remarks>
/// <see cref="Html"/> is read from the raw preview response, because the installed SDK's own
/// response model does not expose it. When the underlying client is not the SDK's concrete type
/// (for example a test double), the SDK's own model is used instead and <see cref="Html"/> is
/// null. The preview page falls back to its Markdown pane whenever this is null.
/// </remarks>
public sealed record NotifyPreviewResult
{
    public string? Subject { get; init; }
    public string? Body { get; init; }
    public string? Html { get; init; }
}
