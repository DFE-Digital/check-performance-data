using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

public sealed class TemplateTestSendViewModel
{
    public required Guid TemplateId { get; init; }
    public required string TemplateName { get; init; }
    public required int VersionNumber { get; init; }
    public required bool IsLive { get; init; }
    public required string PreviewSubject { get; init; }

    /// <summary>Null or blank means "send to me" is disabled — the account has no address.</summary>
    public string? YourEmail { get; init; }

    public required bool CanSendToAddress { get; init; }

    public required bool IsFakeNotify { get; init; }

    /// <summary>The most addresses one test send accepts, from the abuse settings.</summary>
    public required int MaxRecipients { get; init; }
    public IReadOnlyList<string> MarkdownWarnings { get; init; } = [];
    public IReadOnlyList<TemplateTestSendRecord> Recent { get; init; } = [];

    /// <summary>Echoed back on a failed multi-address POST, so the typed list is not lost.</summary>
    public string? Addresses { get; init; }

    /// <summary>Set when the address list itself was invalid — empty, too many, or an entry in the
    /// wrong format — before any send was attempted.</summary>
    public string? AddressesError { get; init; }

    /// <summary>A "send to me" failure — a rate limit, most likely, since it needs no typed input
    /// to go wrong. Shown next to the "Send to yourself" section, separately from the address-list
    /// error above.</summary>
    public string? SelfError { get; init; }

    /// <summary>One row per address once a batch has run — empty until then.</summary>
    public IReadOnlyList<DfE.CheckPerformanceData.Web.Models.NotifyTestEmail.NotifyTestEmailRow> AddressesResults { get; init; } = [];

    public string? AddressesBannerHeading { get; init; }
    public string? AddressesBannerBody { get; init; }
    public bool AddressesBannerIsSuccess { get; init; }

    /// <summary>The "send to me" banner, carried across its redirect via TempData — unchanged from
    /// before the multi-address upgrade.</summary>
    public string? BannerHeading { get; init; }
    public string? BannerBody { get; init; }
    public bool BannerIsSuccess { get; init; }
}
