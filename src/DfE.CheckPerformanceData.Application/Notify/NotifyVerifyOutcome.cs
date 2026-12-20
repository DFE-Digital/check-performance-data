namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>What one key/template verification found.</summary>
public enum NotifyVerifyOutcome
{
    /// <summary>The key was accepted and the template exists with the right shape.</summary>
    Works,

    /// <summary>The key was accepted; no template id was given to check.</summary>
    WorksNoTemplate,

    /// <summary>GOV.UK Notify rejected the key (a 403 or an auth error).</summary>
    KeyRejected,

    /// <summary>The template id does not exist for this key's service.</summary>
    TemplateNotFound,

    /// <summary>The template exists but isn't an email template with a ((subject)) and a ((body)).</summary>
    TemplateWrongShape,

    /// <summary>Anything else — a network failure, a 5xx, or an unrecognised error.</summary>
    Unreachable
}
