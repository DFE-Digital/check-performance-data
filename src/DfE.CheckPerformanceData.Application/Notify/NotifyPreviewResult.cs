namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// What GOV.UK Notify's own preview renderer returned for a template and personalisation.
/// </summary>
/// <remarks>
/// <see cref="Html"/> is null on the SDK version this was built against (GovukNotify 8.1.0) —
/// <c>TemplatePreviewResponse</c> exposes only <c>subject</c> and <c>body</c>, no rendered HTML.
/// The preview page falls back to its Markdown pane when this is null; see the ticket's completion
/// report.
/// </remarks>
public sealed record NotifyPreviewResult
{
    public string? Subject { get; init; }
    public string? Body { get; init; }
    public string? Html { get; init; }
}
