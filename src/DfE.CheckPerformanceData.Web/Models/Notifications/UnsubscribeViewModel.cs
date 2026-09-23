using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class UnsubscribeViewModel
{
    /// <summary>Echoed into the form so the POST carries it. Never logged.</summary>
    public required string Token { get; init; }

    /// <summary>Null when the token is unknown, revoked or expired — all rendered identically.</summary>
    public UnsubscribeTarget? Target { get; init; }
}

public sealed class UnsubscribedViewModel
{
    public required bool Succeeded { get; init; }
}
