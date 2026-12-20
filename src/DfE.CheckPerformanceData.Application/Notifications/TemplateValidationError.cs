namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Field is the name of the form field the error should be linked to, for example "Subject",
/// "Body", "Name", "StartAt" or "EndAt".</summary>
public sealed record TemplateValidationError(string Field, string Message);
