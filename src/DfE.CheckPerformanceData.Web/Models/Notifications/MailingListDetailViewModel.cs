using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record MailingListDetailViewModel
{
    public required MailingListSummary Summary { get; init; }
    public required MailingListFilterQuery Query { get; init; }
    public IReadOnlyList<FilterError> Errors { get; init; } = [];
    public IReadOnlyList<MailingListMember> Members { get; init; } = [];
    public required int Total { get; init; }
    public required int Page { get; init; }
    public required int PageSize { get; init; }
    public required bool CanExport { get; init; }
    public bool CanOpenSubscribers { get; init; }
    public required string ExportUrl { get; init; }
    public MailingListFilterOptions FilterOptions { get; init; } =
        new() { OrganisationTypeIds = [], LocalAuthorities = [] };

    public int TotalPages => PageSize <= 0 || Total <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}
