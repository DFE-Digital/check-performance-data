namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The page of lists the index shows, and how many lists exist before any filter, to tell
/// "none yet" from "none match".</summary>
public sealed record MailingListIndexResult(AdminListPage<MailingListSummary> Lists, int Unfiltered);
