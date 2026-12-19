namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What the schedule page needs besides the version: the instant it was worked out at,
/// whether a scheduled start can still be cancelled, and the warning shown when ending a live
/// version would leave no version in use.</summary>
public sealed record TemplateScheduleContext(DateTime NowUtc, bool CanCancel, string? NoSuccessorWarning);
