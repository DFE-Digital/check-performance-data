namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Result of a confirm POST.</summary>
public sealed record ConfirmSignupOutcome(
    ConfirmSignupResult Result, MailingListDto? List, IReadOnlyList<NameFieldError> NameErrors)
{
    /// <summary>Set instead of <see cref="List"/> when the confirmed link was for a page follow.</summary>
    public ConfirmedPage? Page { get; init; }

    /// <summary>
    /// A new <see cref="SubscriberTokenScope.ManagePreferences"/> token for a subscriber with no DfE
    /// Sign-in account, so the confirmed page can link to their preferences. Null for a signed-in
    /// subscriber, who uses the signed-in settings page.
    /// </summary>
    public string? ManageToken { get; init; }

    public static readonly ConfirmSignupOutcome Invalid = new(ConfirmSignupResult.LinkInvalid, null, []);
}
