namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Restored: the template is active again. AlreadyActive: it was never archived, so
/// nothing changed.</summary>
public enum TemplateRestoreStatus { Restored, AlreadyActive, NotFound }
