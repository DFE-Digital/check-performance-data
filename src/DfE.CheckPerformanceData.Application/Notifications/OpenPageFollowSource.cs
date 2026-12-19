namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// A published page that a visitor who is not signed in can follow by email. It comes from the
/// published content, never from the request.
/// </summary>
public sealed record OpenPageFollowSource(Guid PageId, string Title, bool AskName);
