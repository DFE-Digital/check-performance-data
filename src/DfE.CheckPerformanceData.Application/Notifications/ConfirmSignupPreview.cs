namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a confirmation link resolves to before anything is written — enough to render an editable
/// page, and nothing else. Looking this up never marks the token used. For a page follow,
/// <see cref="PageNodeId"/> is set, <see cref="ListKey"/> is empty and <see cref="ListName"/> is the
/// page title.
/// </summary>
public sealed record ConfirmSignupPreview(
    string ListKey, string ListName, NameCollection NameCollection,
    string? FirstName, string? LastName, Guid? PageNodeId = null);
