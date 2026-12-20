namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The draft and the published version of one template, read-only (no draft is created).</summary>
public sealed record EmailTemplateDetail
{
    public required EmailTemplateSummary Summary { get; init; }
    public EmailTemplateVersionDto? Draft { get; init; }
    public EmailTemplateVersionDto? Published { get; init; }
}
