using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed class EmailLogIndexViewModel
{
    public required EmailLogPage Page { get; init; }

    /// <summary>The status filter as it appears in the query string; empty for every row.</summary>
    public required string Status { get; init; }

    /// <summary>The text searched for, trimmed; empty when there is no search.</summary>
    public string Search { get; init; } = "";

    public required int CurrentPage { get; init; }
    public required int TotalPages { get; init; }

    /// <summary>The subscriber id for each recipient address that has one, so a row can link to
    /// the person page by id. The address never goes in a URL.</summary>
    public IReadOnlyDictionary<string, Guid> SubscriberIds { get; init; } = new Dictionary<string, Guid>();

    public bool CanOpenSubscribers { get; init; }
    public bool CanOpenSends { get; init; }

    /// <summary>Whether the viewer may resend and delete. Without it the buttons are not shown.</summary>
    public bool CanManage { get; init; }
}
