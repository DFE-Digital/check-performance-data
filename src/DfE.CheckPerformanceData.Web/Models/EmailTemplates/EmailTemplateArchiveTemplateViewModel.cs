using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed record EmailTemplateArchiveTemplateViewModel
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Why the template cannot be archived; empty when it can be.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    /// <summary>True when this page is the answer to a refused archive rather than a first visit.</summary>
    public bool Posted { get; init; }
}
