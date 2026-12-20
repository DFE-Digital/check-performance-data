namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record SystemEmailTemplate(
    string Key, string Name, string Description, string Trigger, string DefaultSubject, string DefaultBody);
