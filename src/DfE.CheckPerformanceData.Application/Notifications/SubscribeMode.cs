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

public static class SubscribeModes
{
    public const string Page = "page";
    public const string List = "list";

    /// <summary>
    /// Props come from free-form JSON that an import or a hand-edited bundle can put anything in, so
    /// an unrecognised mode resolves to Page rather than throwing on a visitor's page render.
    /// </summary>
    public static SubscribeMode Parse(string? value) =>
        string.Equals(value?.Trim(), List, StringComparison.OrdinalIgnoreCase)
            ? SubscribeMode.List
            : SubscribeMode.Page;
}
