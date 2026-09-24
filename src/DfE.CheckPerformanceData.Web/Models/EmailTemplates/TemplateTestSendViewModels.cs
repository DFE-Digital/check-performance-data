using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed class TemplateTestSendViewModel
{
    public required Guid TemplateId { get; init; }
    public required string TemplateName { get; init; }
    public required int VersionNumber { get; init; }
    public required bool IsPublished { get; init; }
    public required string PreviewSubject { get; init; }

    /// <summary>Null or blank means "send to me" is disabled — the account has no address.</summary>
    public string? YourEmail { get; init; }

    public required bool CanSendToAddress { get; init; }

    /// <summary>False when the recipient hasher has no key, so a typed-address send can never
    /// succeed. Distinct from <see cref="CanSendToAddress"/>, which is a permission check.</summary>
    public required bool TypedAddressAvailable { get; init; }

    public required bool IsFakeNotify { get; init; }
    public IReadOnlyList<string> MarkdownWarnings { get; init; } = [];
    public IReadOnlyList<TemplateTestSendRecord> Recent { get; init; } = [];

    /// <summary>Echoed back on a failed typed-address POST, so the value is not lost.</summary>
    public string? Address { get; init; }

    public string? AddressError { get; init; }

    /// <summary>A "send to me" failure — a rate limit, most likely, since it needs no typed input
    /// to go wrong. Shown next to the "Send to yourself" section, separately from the typed-address
    /// error above.</summary>
    public string? SelfError { get; init; }

    public string? BannerHeading { get; init; }
    public string? BannerBody { get; init; }
    public bool BannerIsSuccess { get; init; }
}
