using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifySettingsIndexViewModel
{
    public required string ServiceLabel { get; init; }
    public required bool IsLive { get; init; }
    public required bool SendingEnabled { get; init; }

    /// <summary>Whether sign-ups and page follows that nobody confirmed are deleted automatically.</summary>
    public bool UnconfirmedDeleteEnabled { get; init; } = true;
    public int UnconfirmedDeleteDays { get; init; } = 7;
    public required int Version { get; init; }

    public required bool HasApiKey { get; init; }
    public string? ApiKeyName { get; init; }
    public string? ApiKeyLast4 { get; init; }
    public required ValueSource ApiKeySource { get; init; }

    public string? TemplateId { get; init; }
    public required ValueSource TemplateIdSource { get; init; }

    public string? ReplyToId { get; init; }
    public required ValueSource ReplyToIdSource { get; init; }

    public required IReadOnlyList<string> ConfiguredValueWarnings { get; init; }

    /// <summary>Whether the stored admin API key exists but could not be decrypted — a different
    /// situation from a malformed configuration value, and given its own copy rather than being
    /// folded into <see cref="ConfiguredValueWarnings"/>.</summary>
    public required bool AdminKeyUnreadable { get; init; }

    /// <summary>Whether the current user holds notification-test-email, gating the "Send a test
    /// email" link — a more capable relay than a template test, so it can be withheld without a
    /// deployment even from a notification-settings holder.</summary>
    public required bool CanSendTestEmail { get; init; }

    /// <summary>
    /// Whether this host has dev impersonation, and so offers a replacement for the impersonated
    /// user's address. Never true in Production.
    /// </summary>
    public bool ImpersonationEmailAvailable { get; init; }

    /// <summary>The address an impersonated session in this browser is using.</summary>
    public string? ImpersonationEmail { get; init; }

    public string? BannerHeading { get; init; }
    public string? BannerBody { get; init; }
    public bool BannerIsSuccess { get; init; }
}

public sealed class NotifyApiKeyFormModel
{
    public required int Version { get; init; }
    public string? ApiKey { get; init; }
    public string? ApiKeyError { get; init; }
    public bool HasExistingKey { get; init; }
}

public sealed class NotifyRemoveApiKeyViewModel
{
    public required int Version { get; init; }
    public required string Last4 { get; init; }
    public required bool WillFallBackToConfiguration { get; init; }
}

public sealed class NotifyIdsFormModel
{
    public required int Version { get; init; }
    public string? GenericEmailTemplateId { get; init; }
    public string? GenericEmailTemplateIdError { get; init; }
    public string? ReplyToId { get; init; }
    public string? ReplyToIdError { get; init; }
}

public sealed class NotifySendingFormModel
{
    public required int Version { get; init; }
    public bool? SendingEnabled { get; init; }
    public string? Error { get; init; }
}

public sealed class DevImpersonationEmailViewModel
{
    public string? Email { get; init; }
    public string? ErrorMessage { get; init; }
    public bool HasReplacement { get; init; }

    /// <summary>The address this browser's impersonated role uses when no replacement is set.</summary>
    public string DefaultEmail { get; init; } = DfE.CheckPerformanceData.Web.Authentication.DevImpersonationTicketBuilder.SyntheticEmail;
}

public sealed class NotifyUnconfirmedSignupsFormModel
{
    public required bool DeleteEnabled { get; init; }
    public string? Days { get; init; }
    public string? DaysError { get; init; }
}
