namespace DfE.CheckPerformanceData.Application.Notifications;

/// <param name="Cadence">Daily or Weekly.</param>
/// <param name="Status">What happened.</param>
/// <param name="SendId">The summary send, when one was queued.</param>
/// <param name="Recipients">How many addresses the summary send has a row for.</param>
/// <param name="Items">How many held changes the summary send now carries.</param>
/// <param name="Error">What the gather threw, when the status is <see cref="DigestGatherStatus.Failed"/>.</param>
public sealed record DigestGatherResult(
    string Cadence, DigestGatherStatus Status, Guid? SendId = null, int Recipients = 0, int Items = 0,
    Exception? Error = null);
