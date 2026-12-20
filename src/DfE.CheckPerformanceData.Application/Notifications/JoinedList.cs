namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record JoinedList(Guid MailingListId, string Key, string Name, DateTime SinceUtc);
