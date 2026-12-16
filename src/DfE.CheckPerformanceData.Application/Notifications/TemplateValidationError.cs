namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Field is "Subject" or "Body" — matches the form field the error should be linked to.</summary>
public sealed record TemplateValidationError(string Field, string Message);
