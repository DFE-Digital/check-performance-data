namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Whether a confirm POST succeeded, and why not when it did not.</summary>
public enum ConfirmSignupResult
{
    /// <summary>The address is confirmed and the list joined, with whichever names were submitted.</summary>
    Confirmed,

    /// <summary>The token is unknown, expired, revoked, already used, or scoped to something else.</summary>
    LinkInvalid,

    /// <summary>The token is still live, but a submitted name failed <see cref="SubscriberNameRules"/>.</summary>
    InvalidName
}
