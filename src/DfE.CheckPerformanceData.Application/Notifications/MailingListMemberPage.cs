namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One page of a filtered, ordered membership listing.</summary>
public sealed record MailingListMemberPage
{
    public required IReadOnlyList<MailingListMember> Members { get; init; }
    public required int Total { get; init; }
}
