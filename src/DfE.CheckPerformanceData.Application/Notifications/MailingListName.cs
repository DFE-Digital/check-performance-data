namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A mailing list's key and name, without its member counts.</summary>
public sealed record MailingListName(string Key, string Name);
