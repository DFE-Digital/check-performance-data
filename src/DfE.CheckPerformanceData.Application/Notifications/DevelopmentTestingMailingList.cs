namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A mailing list the development data creates, as it is put back on every seed.</summary>
public sealed record DevelopmentTestingMailingList(
    string Key, string Name, string Description, bool IsActive, NameCollection NameCollection);
