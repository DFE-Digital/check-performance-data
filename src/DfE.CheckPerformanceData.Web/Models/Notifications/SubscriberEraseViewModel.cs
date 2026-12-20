using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SubscriberEraseViewModel
{
    public required Guid Id { get; init; }
    public required string Email { get; init; }
    public int AccountCount { get; init; }
    public int ListCount { get; init; }
    public int PageCount { get; init; }
    public int SentEmailCount { get; init; }
    public string? Choice { get; init; }
    public bool Confirmed { get; init; }
    public string? ChoiceError { get; init; }
    public string? ConfirmError { get; init; }

    /// <summary>Set when the address changed after the operator opened the page; the page is
    /// re-shown with the current address and nothing was erased.</summary>
    public string? ChangedNotice { get; init; }
}
