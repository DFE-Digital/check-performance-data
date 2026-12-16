namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of results plus the count across every page.</summary>
public sealed record AdminPagedResult<T>(IReadOnlyList<T> Items, int Total);
