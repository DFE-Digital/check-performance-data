using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record MailingListDeleteViewModel
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required int TotalMembers { get; init; }
}
