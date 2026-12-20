using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>
/// The page a confirmation link lands on: shows whichever name was typed at signup, editable, and
/// asks for an explicit confirm before anything is stored.
/// </summary>
public sealed class ConfirmSignupViewModel
{
    public required string Token { get; init; }

    /// <summary>False when the link is unknown, expired, revoked or already used.</summary>
    public bool Valid { get; init; }

    /// <summary>The list name, or the page title when <see cref="ForPage"/> is true.</summary>
    public string? ListName { get; init; }

    /// <summary>True when the link confirms following a page, not joining a list.</summary>
    public bool ForPage { get; init; }

    public NameCollection NameCollection { get; init; } = NameCollection.None;

    public string? FirstName { get; init; }
    public string? LastName { get; init; }

    public IReadOnlyList<NameFieldError> NameErrors { get; init; } = [];
}
