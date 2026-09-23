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

/// <summary>
/// A preview result. <see cref="Composed"/> — what this service would actually hand Notify — is
/// always present; the rest describes whether Notify's own rendering was reachable.
/// </summary>
public sealed record EmailTemplatePreview
{
    /// <summary>What we send to Notify. Always shown, live or degraded.</summary>
    public required RenderedTemplate Composed { get; init; }

    /// <summary>Notify's rendered HTML. Null when degraded.</summary>
    public string? NotifyHtml { get; init; }

    public string? NotifySubject { get; init; }

    public bool LiveAvailable { get; init; }

    /// <summary>For logs only — never shown to the administrator verbatim.</summary>
    public string? UnavailableReason { get; init; }
}
