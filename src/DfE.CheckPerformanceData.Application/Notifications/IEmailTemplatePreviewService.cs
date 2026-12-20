namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Previews a rendered template through GOV.UK Notify's own renderer, degrading gracefully when
/// Notify is unavailable, unconfigured, or the fake. Sits behind the admin area's preview pane and
/// the "save and preview" flow.
/// </summary>
public interface IEmailTemplatePreviewService
{
    Task<EmailTemplatePreview> PreviewAsync(
        Guid versionId, int minorVersion, string sampleKey, RenderedTemplate composed,
        CancellationToken cancellationToken = default);
}
