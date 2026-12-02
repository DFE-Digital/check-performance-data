namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides if a visitor who is not signed in can give an email address to join a mailing list.
/// </summary>
public interface IOpenSignupSourceCheck
{
    /// <summary>
    /// True only when <paramref name="sourcePageId"/> is a content page whose published version
    /// has an Email sign-up widget for <paramref name="listKey"/> in list mode, with "Only people
    /// signed in with DfE Sign-in can sign up" unticked. Each other case returns false, and the
    /// visitor must sign in.
    /// </summary>
    Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default);
}
