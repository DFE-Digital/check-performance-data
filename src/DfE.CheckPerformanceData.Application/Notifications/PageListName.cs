namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The name of a page's follower list. <see cref="IsCustom"/> is false for the default name.</summary>
public sealed record PageListName(string Name, bool IsCustom);
