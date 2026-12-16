using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SuppressionsIndexViewModel
{
    public required IReadOnlyList<SuppressedRowViewModel> Rows { get; init; }
    public required int Total { get; init; }

    /// <summary>Distinct suppressed addresses, the same figure the statistics dashboard tile and
    /// the mailing-list admin screens show — can be lower than <see cref="Total"/> when an address
    /// is shared across more than one subscriber row.</summary>
    public required int AddressCount { get; init; }

    /// <summary>Of <see cref="AddressCount"/>, how many are suppressed because an administrator
    /// turned them off manually rather than because of a delivery failure.</summary>
    public required int ManualCount { get; init; }

    /// <summary>True when the user also holds the Subscribers section, which lifting needs. The
    /// page then offers the lift link on each row.</summary>
    public bool CanLift { get; init; }

    public required int Page { get; init; }
    public required int PageSize { get; init; }

    public int TotalPages => PageSize <= 0 || Total <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}
