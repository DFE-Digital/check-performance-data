using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// The "Get emails about this page" form for a visitor who is not signed in.
/// </summary>
public sealed class FollowPageViewModel
{
    public required Guid PageId { get; init; }

    /// <summary>Null when the page does not allow this form. Comes from the published page.</summary>
    public string? PageTitle { get; init; }

    /// <summary>True when the Email sign-up widget asks for a name. Both name fields are optional.</summary>
    public bool AskName { get; init; }

    /// <summary>True when the visitor must sign in to follow the page: the page shows a sign-in
    /// link and no address field.</summary>
    public bool SignInOnly { get; init; }

    /// <summary>Echoed back so a rejected form does not make the person retype their address.</summary>
    public string? Email { get; init; }

    public string? FirstName { get; init; }
    public string? LastName { get; init; }

    /// <summary>Set only when the request was refused.</summary>
    public OpenSignupOutcome? Outcome { get; init; }

    /// <summary>Field-level messages when <see cref="Outcome"/> is InvalidName.</summary>
    public IReadOnlyList<NameFieldError> NameErrors { get; init; } = [];

    /// <summary>The route the "sign in" button posts to. The post starts the sign-in, and the return follows the page.</summary>
    public string SignInHref => $"/notifications/sign-in?page={PageId}";
}
