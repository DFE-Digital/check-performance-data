using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class DevImpersonationEmailViewModel
{
    public string? Email { get; init; }
    public string? ErrorMessage { get; init; }
    public bool HasReplacement { get; init; }

    /// <summary>The address this browser's impersonated role uses when no replacement is set.</summary>
    public string DefaultEmail { get; init; } = DfE.CheckPerformanceData.Web.Authentication.DevImpersonationTicketBuilder.SyntheticEmail;
}
