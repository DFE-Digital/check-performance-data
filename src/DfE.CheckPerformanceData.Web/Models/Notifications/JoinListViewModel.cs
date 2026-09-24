using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class JoinListViewModel
{
    public required string ListKey { get; init; }

    /// <summary>Null when no such list exists, or it has been closed.</summary>
    public string? ListName { get; init; }

    /// <summary>True when the list exists but is closed — distinct from not existing at all, so the
    /// page can say so rather than showing the same generic "not available" message for both.</summary>
    public bool IsClosed { get; init; }

    /// <summary>Echoed back so a rejected form does not make the person retype their address.</summary>
    public string? Email { get; init; }

    /// <summary>Set only when the request was refused. Accepted requests render the same page regardless.</summary>
    public OpenSignupOutcome? Outcome { get; init; }

    public bool Confirmed { get; init; }
}
