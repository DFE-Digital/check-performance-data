using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The outcome of a multi-address submission. When any field fails validation the
/// matching error is set, nothing was sent and no limiter slot was spent; otherwise
/// <see cref="Outcomes"/> holds one entry per address, in order, each either sent through the
/// mailer or refused by a rate limit.</summary>
public sealed record TestEmailBatchResult
{
    public string? ToError { get; init; }
    public string? SubjectError { get; init; }
    public string? BodyError { get; init; }
    public IReadOnlyList<TestSendBatchOutcome<TestEmailSendResult>> Outcomes { get; init; } = [];

    public bool IsValid => ToError is null && SubjectError is null && BodyError is null;
}
