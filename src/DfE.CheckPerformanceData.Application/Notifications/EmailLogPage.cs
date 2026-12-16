namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record EmailLogPage(IReadOnlyList<EmailLogEntryView> Entries, int Total);
