using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the test-send page needs to render its GET.</summary>
public sealed record TemplateTestSendContext(
    Guid TemplateId, string TemplateKey, string TemplateName, int VersionNumber, bool IsLive,
    string PreviewSubject, IReadOnlyList<string> MarkdownWarnings);
