namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides if a visitor who is not signed in can give an email address to join a mailing list or
/// to follow a page.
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

    /// <summary>
    /// True only when <paramref name="sourcePageId"/> is a content page whose published version
    /// has an Email sign-up widget for <paramref name="listKey"/> in list mode. The sign-in setting
    /// of the widget does not matter. A signed-in visitor can join a list only from such a page.
    /// </summary>
    Task<bool> OffersListAsync(Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// The page a visitor who is not signed in can follow by email, or null. Not null only when
    /// <paramref name="sourcePageId"/> is a content page whose published version has an Email
    /// sign-up widget in page mode with "Only people signed in with DfE Sign-in can sign up"
    /// unticked. The result has the page title, and asks for a name when one of those widgets
    /// asks for it.
    /// </summary>
    Task<OpenPageFollowSource?> GetOpenPageFollowAsync(
        Guid? sourcePageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when <paramref name="pageId"/> is a page that exists, is not deleted and has a live
    /// published version. A follow of any other page is refused.
    /// </summary>
    Task<bool> IsPublishedPageAsync(Guid pageId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A published page that a visitor who is not signed in can follow by email. It comes from the
/// published content, never from the request.
/// </summary>
public sealed record OpenPageFollowSource(Guid PageId, string Title, bool AskName);
