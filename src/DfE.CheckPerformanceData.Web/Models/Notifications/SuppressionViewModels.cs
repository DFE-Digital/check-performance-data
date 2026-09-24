using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SuppressionsIndexViewModel
{
    public required IReadOnlyList<SuppressedRowViewModel> Rows { get; init; }
    public required int Total { get; init; }
    public required int Page { get; init; }
    public required int PageSize { get; init; }

    public int TotalPages => PageSize <= 0 || Total <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public sealed record SuppressedRowViewModel
{
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }
    public required string ReasonText { get; init; }
    public required DateTime SuppressedAtUtc { get; init; }
    public required bool SignedIn { get; init; }
}

public sealed record ConfirmLiftViewModel
{
    public required Guid SubscriberId { get; init; }
    public required string Email { get; init; }
    public required string ReasonText { get; init; }
    public required DateTime SuppressedAtUtc { get; init; }
}

/// <summary>Turns a stored suppression reason into the words an administrator reads.</summary>
public static class SuppressionReasonText
{
    public static string For(string reason) => reason switch
    {
        SuppressionReasons.PermanentFailure => "Email address does not exist (permanent failure)",
        SuppressionReasons.RepeatedTemporaryFailure => "Three failed deliveries in a row",
        _ => reason
    };
}
