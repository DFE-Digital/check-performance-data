namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A page on the preferences page. <see cref="Path"/> has no leading slash.</summary>
public sealed record TokenPreferencesPage(Guid Id, string Title, string Path);
