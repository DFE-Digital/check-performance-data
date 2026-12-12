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

    public string? FirstName { get; init; }
    public string? LastName { get; init; }

    /// <summary>Whether this list asks for names, and how strictly — drives which fields the form
    /// shows and whether they are marked optional.</summary>
    public NameCollection NameCollection { get; init; } = NameCollection.None;

    /// <summary>Set only when the request was refused. Accepted requests render the same page regardless.</summary>
    public OpenSignupOutcome? Outcome { get; init; }

    /// <summary>Field-level messages when <see cref="Outcome"/> is InvalidName.</summary>
    public IReadOnlyList<NameFieldError> NameErrors { get; init; } = [];

    public bool Confirmed { get; init; }

    /// <summary>True for the signed-in, names-only variant of this page: no address field, because
    /// the address is the one already proved by DfE Sign-in.</summary>
    public bool IsSignedIn { get; init; }

    /// <summary>The content page whose Email sign-up widget sent the visitor here, when it sent
    /// one. The form posts it back, so the server can check the page again.</summary>
    public Guid? From { get; init; }

    /// <summary>True when a visitor who is not signed in must sign in to join: the page shows a
    /// sign-in link and no address field.</summary>
    public bool SignInOnly { get; init; }

    /// <summary>True for the page that asks a signed-in visitor before it joins them. Its button
    /// posts the join with an antiforgery token. <see cref="Email"/> holds their sign-in address.</summary>
    public bool ConfirmJoin { get; init; }

    /// <summary>True when a signed-in visitor asked to join a list that no published page offers.
    /// The page then says the list is not available and shows no form.</summary>
    public bool NotOffered { get; init; }

    /// <summary>The one-time value for the sign-in link (see <c>ListJoinIntents</c>). Null when the
    /// page shows no sign-in link.</summary>
    public string? SignInIntent { get; init; }

    /// <summary>True when the Check your email or confirmed page is about following a page.
    /// <see cref="ListName"/> then holds the page title.</summary>
    public bool ForPage { get; init; }

    /// <summary>The confirmed page's address, with a leading slash, for the link back to it.</summary>
    public string? PagePath { get; init; }

    /// <summary>The preferences link of a subscriber with no DfE Sign-in account, shown once on
    /// the confirmed page. Null for a signed-in subscriber.</summary>
    public string? ManagePath { get; init; }
}
