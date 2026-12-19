namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The page that a confirmed page follow is for. <see cref="Path"/> has no leading slash.</summary>
public sealed record ConfirmedPage(Guid Id, string Title, string Path);
