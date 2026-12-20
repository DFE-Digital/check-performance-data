namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The set of things an administrator-authored email can be sent for. Deciding this up front — a
/// small, closed list rather than an open string — is what lets a placeholder be validated against
/// "the emails this trigger can send" instead of "every placeholder anyone has ever typed".
/// </summary>
public static class EmailTemplateTriggers
{
    public const string PagePublished = "PagePublished";
    public const string ListSignupConfirmation = "ListSignupConfirmation";
    public const string PageFollowConfirmation = "PageFollowConfirmation";
    public const string PageFollowWelcome = "PageFollowWelcome";
    public const string ListJoined = "ListJoined";
    public const string PageDigest = "PageDigest";

    public static readonly IReadOnlyList<string> All =
        [PagePublished, ListSignupConfirmation, PageFollowConfirmation, PageFollowWelcome, ListJoined, PageDigest];
}
