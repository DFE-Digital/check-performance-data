namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a <c>subscribe</c> widget signs someone up to. One widget with two modes rather than two
/// widget types, following the <c>pagenav</c> precedent: the control, its chrome and its state
/// handling are identical, and only the target differs.
/// </summary>
public enum SubscribeMode
{
    /// <summary>Email me when the page carrying this widget changes. Signed-in visitors only.</summary>
    Page,

    /// <summary>
    /// Add me to a named mailing list. A visitor who is not signed in can give an email address
    /// only when the widget's <c>requireSignIn</c> setting is false (see <see cref="IOpenSignupSourceCheck"/>).
    /// </summary>
    List
}
