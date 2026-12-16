namespace DfE.CheckPerformanceData.Application.Notify;

public sealed record NotifyVerifyResult
{
    public required NotifyVerifyStatus Status { get; init; }

    /// <summary>Set alongside <see cref="NotifyVerifyStatus.RateLimited"/>.</summary>
    public DateTime? ResetsAtUtc { get; init; }

    /// <summary>Set alongside <see cref="NotifyVerifyStatus.RateLimited"/>: the limit that refused
    /// it, so the message names the actual configured number rather than a literal.</summary>
    public int? LimitValue { get; init; }
}
